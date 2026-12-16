# Stratégie de sécurité

Ce document ne contient que ce qui découle des règles de gestion ([gestion-rules.md](gestion-rules.md)) et ce qui est nécessaire pour les sécuriser. Chaque mesure cite sa règle (RG) ou sa décision d'architecture (ADR).

## §1. Ce qu'on protège

| Bien | Pourquoi c'est sensible |
|---|---|
| Paiements, comptes, catégories, abonnements d'un utilisateur | Révèlent sa vie (santé, loyer, habitudes, revenus) |
| Accès aux banques via Salt Edge | Un accès volé permet de lire les comptes de tous les utilisateurs |
| Comptes Keycloak | Donnent accès à toutes les données d'un utilisateur |
| Secrets (clés Salt Edge, base, Keycloak) | Ouvrent tout le reste |

## §2. Menaces principales

| # | Menace | Mesures |
|---|---|---|
| M1 | Un utilisateur lit ou modifie les données d'un autre | §4 |
| M2 | Vol ou falsification d'un jeton de connexion | §3 |
| M3 | Faux appel (callback) Salt Edge, ou vol des clés Salt Edge | §6, §8 |
| M4 | Injection SQL ou entrée hostile | §5, §7 |
| M5 | Fuite par les journaux, les e-mails ou les exports | §9, §10, §11 |
| M6 | Abus : épuisement des connexions payantes, actualisations en boucle, inscription en masse | §3, §6, §7 |
| M7 | Dépendance logicielle compromise | §12 |
| M8 | Perte ou vol de la base et de ses sauvegardes | §5 |

## §3. Authentification (RG-USR-01 à RG-USR-04, RG-RGPD-02, ADR 0003)

Keycloak, configuré par un realm versionné dans le dépôt :
- Mot de passe de 12 caractères au moins, différent du nom d'utilisateur et de l'adresse e-mail ; blocage de 15 minutes après 5 échecs consécutifs (RG-USR-02). La liste des mots de passe compromis s'ajoute au déploiement : la règle de Keycloak exige ce fichier sur le serveur ([deploiement.md](deploiement.md), §2).
- HTTPS exigé par le realm pour toutes les adresses (`sslRequired: all`) ; seul le script de lancement local accepte HTTP depuis la machine du développeur.
- Adresse e-mail confirmée obligatoire (RG-USR-03) ; double authentification par application d'authentification proposée (RG-USR-04).
- Client du frontend : client public, flux Authorization Code avec PKCE `S256` obligatoire, adresses de redirection exactes (pas de joker). Flux implicite et connexion par mot de passe direct (« direct access grants ») désactivés. La redirection utilise le schéma propre à l'application tant qu'aucun domaine n'existe ; dès qu'il existe, elle passe à un lien HTTPS revendiqué par l'application (RFC 8252), par la variable `KC_MOBILE_REDIRECT_URI`, sans changer le realm.
- Jeton d'accès valable 5 minutes. Jeton de rafraîchissement à usage unique (rotation) : un jeton rejoué invalide la session.
- Le client de service de l'API n'a que le rôle `manage-users` du realm et la portée `kc-admin-api` exigée par l'API d'administration (Keycloak n'offre pas de rôle limité à la suppression) ; l'API ne s'en sert que pour supprimer un compte et vérifier qu'il existe encore (RG-RGPD-02). Son secret est fourni par le gestionnaire de secrets, jamais par le dépôt.
- Le profil Keycloak ne demande que l'adresse e-mail : ni nom ni prénom (minimisation).
- Inscription en masse (M6) : Keycloak n'a pas de limite d'inscription. Le proxy inverse placé devant lui limite par adresse IP les envois des formulaires d'inscription, de mot de passe oublié et de renvoi de l'e-mail de vérification (exemple : `keycloak/nginx-exemple.conf`). L'adresse confirmée (RG-USR-03) empêche d'utiliser un compte créé avec l'adresse d'un tiers.
- E-mails de Keycloak : STARTTLS et authentification SMTP par défaut ; une configuration absente fait échouer l'envoi au lieu de l'envoyer en clair.
- Événements de Keycloak : connexions, échecs et actions d'administration sont enregistrés dans sa base et conservés 6 mois (§9), sans le détail des objets modifiés. Ils ne sont pas écrits dans le journal du serveur, car ils contiennent l'adresse e-mail.
- La CI importe le realm versionné dans Keycloak et relit tous ces réglages par l'API d'administration (`keycloak/verifier-realm.sh`). Elle rejoue aussi l'inscription, la connexion, le blocage après 5 échecs, les refus faits au client de l'application et la suppression d'un compte (`keycloak/tester-comptes.sh`).

L'API (serveur de ressources) refuse tout jeton dont la signature, l'émetteur, l'audience ou l'expiration ne sont pas valides, ou dont le client émetteur (`azp`) n'est pas celui de l'application (`Keycloak:ClientsAutorises`) : un jeton obtenu par un autre client du realm ne donne pas accès à l'API. Elle n'accepte que l'algorithme de signature configuré dans Keycloak (jamais `none`), avec une tolérance d'horloge de 30 secondes au plus. Les clés publiques viennent du point JWKS de Keycloak et sont mises en cache.

Suppression du compte (RG-RGPD-02) : l'API exige une authentification de moins de 5 minutes, lue dans la revendication `auth_time` du jeton. Un jeton déjà émis reste valide quelques minutes après la suppression : avant de créer un profil, l'API demande à Keycloak si le compte existe encore, et refuse sinon. Si Keycloak ne répond pas, elle refuse aussi et ne crée rien.

## §4. Isolation entre utilisateurs (RG-USR-08, ADR 0002)

C'est la menace n° 1. Quatre protections indépendantes :

1. **Application** : chaque requête filtre sur l'utilisateur courant (filtres globaux EF Core). L'identifiant de l'utilisateur vient toujours du jeton, jamais d'un paramètre de la requête.
2. **Row Level Security PostgreSQL** (MPD) : activée et forcée sur toutes les tables ; l'application se connecte avec `walletflow_api`, qui n'est pas propriétaire des tables et ne peut pas passer outre. L'utilisateur courant est posé au début de chaque transaction par `set_config('app.sub_keycloak', …, true)` puis `set_config('app.utilisateur_id', …, true)`, **toujours en local à la transaction**, jamais pour la session : une connexion réutilisée du pool ne garde rien de la requête précédente. Sans valeur, aucune ligne n'est visible ; une valeur invalide fait échouer la requête.
3. **Liens vérifiés dans la base** : les clés étrangères ignorent la RLS. Les clés étrangères composites (avec l'identifiant de l'utilisateur) et les déclencheurs `verifier_categorie_visee` et `verifier_categorie` empêchent de rattacher une ligne à la catégorie, la connexion ou l'abonnement d'un autre.
4. **Tests** : les 70 tests du MPD ([mpd-tests.sql](merise/mpd-tests.sql)), et en phase 1 un test qui parcourt toutes les routes de l'API et vérifie qu'aucune ne répond sans jeton ni ne renvoie ou ne modifie les données d'un autre utilisateur, sur la vraie base.

Traitements en arrière-plan : `walletflow_systeme` sert seulement à parcourir tous les utilisateurs (connexions à synchroniser, purges, inactivité). Tout traitement qui lit ou écrit les données d'un utilisateur se fait avec `walletflow_api`, dans le contexte de cet utilisateur.

## §5. Base de données (ADR 0002, ADR 0006)

- Trois rôles : `walletflow_proprietaire` (scripts de schéma seulement), `walletflow_api` (application), `walletflow_systeme` (planification et purges). Aucun droit à `PUBLIC`. Les colonnes qui ne doivent jamais changer (identifiants, propriétaire, dates de création) ne sont pas modifiables par l'application.
- Les mots de passe des rôles sont créés au déploiement, dans le gestionnaire de secrets ; jamais dans un script.
- Requêtes uniquement paramétrées (EF Core) ; aucune concaténation de texte dans du SQL.
- La base n'est jamais exposée sur Internet ; connexions chiffrées (`sslmode=verify-full`) en production.
- Sauvegardes chiffrées, conservées 30 jours au plus (RG-RGPD-03), restauration testée avant la mise en production.
- Les tables de Wolverine (outbox) sont créées par le script de schéma, pas par l'application au démarrage : `walletflow_api` ne crée aucune table.

## §6. Salt Edge (RG-CNX-*, RG-SYN-*, ADR 0004)

- Clés `App-id` et `Secret` dans le gestionnaire de secrets, utilisées seulement par le module Banking. Clés distinctes entre test et production.
- Aucune donnée personnelle envoyée : le client Salt Edge est identifié par `identifiant_externe`, un UUID aléatoire sans lien avec l'utilisateur (RG-CNX-02).
- **Callbacks** : authenticité vérifiée selon le mécanisme fourni par Salt Edge (à confirmer dans sa documentation en phase 3), taille limitée, traitement idempotent. Le contenu d'un callback n'est jamais cru tel quel : il sert seulement de signal, et l'état de la connexion est relu par un appel authentifié à l'API Salt Edge. Un callback qui vise une connexion ou un client inconnu est ignoré et journalisé.
- **Minimisation** (RG-CNX-01, RG-SYN-04) : seules les données listées dans les règles sont enregistrées. Ne sont **jamais** stockés : soldes, identité du titulaire, IBAN ou numéro de compte des contreparties, réponse brute de Salt Edge. Si le nom d'un compte fourni par la banque ressemble à un numéro de compte ou à un IBAN, seuls ses 4 derniers caractères sont gardés (« Compte •••• 1234 »). Les textes venus de la banque perdent, avant d'être enregistrés, leurs caractères de contrôle et les caractères invisibles qui inversent le sens d'écriture : ils ne peuvent ni déguiser un libellé, ni couper un numéro pour échapper au masquage.
- **Montants** : Salt Edge les envoie en nombres JSON. Ils sont lus directement en `decimal` depuis le texte JSON, jamais via un `double`, pour ne perdre aucun centime.
- **Abus** (M6) : 5 connexions par utilisateur, vérifiées dans la base (RG-CNX-03) ; actualisation à la demande refusée avant `next_refresh_possible_at` (RG-SYN-03), plus la limite de débit du §7.

## §7. API HTTP

- HTTPS seulement (TLS 1.2 au moins), HSTS ; aucune réponse en HTTP simple.
- CORS limité à l'adresse du frontend ; en-têtes `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, `Cache-Control: no-store` sur les réponses qui contiennent des données.
- Limite de débit (limiteur intégré d'ASP.NET Core) par utilisateur pour les appels authentifiés, par adresse IP pour les appels sans jeton valide (une adresse IP peut être partagée par des milliers d'abonnés mobiles), plus stricte sur les opérations coûteuses : connexion d'une banque, actualisation, renouvellement, export, suppression du compte. Chaque opération coûteuse a son propre compteur : des actualisations ne retardent ni l'export ni la suppression (RG-RGPD-01, RG-RGPD-02).
- Les callbacks de Salt Edge, qui viennent de quelques adresses pour tous les utilisateurs, ont leur propre limite par adresse et ne consomment pas celle des appels anonymes.
- L'adresse IP du client est lue dans `X-Forwarded-For` seulement quand la requête vient du proxy inverse déclaré (adresses ou réseaux) ; hors développement, l'API refuse de démarrer sans lui, comme sans la liste de ses noms d'hôte publics.
- Validation de chaque entrée (FluentValidation) avec les mêmes bornes que la base (longueurs, formats, listes de valeurs) ; taille maximale des requêtes ; pagination plafonnée.
- Objets d'entrée explicites : aucun champ non prévu n'est lié (pas d'affectation de masse), en particulier jamais `id_utilisateur`.
- Erreurs au format ProblemDetails sans trace technique ni détail de la base, avec un code stable, y compris pour un JSON illisible ou un champ du mauvais type ; chaque règle de validation a son propre code. Une ressource d'un autre utilisateur répond 404, comme une ressource inexistante.
- Un champ obligatoire absent est refusé : il ne prend jamais une valeur par défaut.
- La documentation interactive de l'API (Scalar) n'est pas servie en production.

## §8. Secrets

- En local : secrets utilisateur de .NET (`dotnet user-secrets`). En production : gestionnaire de secrets de l'hébergeur.
- Aucun secret dans le dépôt, vérifié par gitleaks en CI. L'application refuse de démarrer en production si un secret manque.
- Rotation possible sans redéploiement du code ; rotation immédiate en cas de doute.

## §9. Journaux

- Jamais dans les journaux : jetons, adresses e-mail, montants, libellés, noms de marchands ou de comptes. Les messages de journal sont générés à la compilation (`LoggerMessage`) et ne prennent que des identifiants internes et des codes ; l'utilisateur y apparaît par son identifiant interne seulement.
- **Journal de sécurité** : connexion bancaire créée, renouvelée ou supprimée ; suppression de compte demandée (par l'utilisateur ou pour inactivité) puis terminée ; accès refusé (403, dont une authentification trop ancienne pour supprimer le compte, violation RLS) ; callback Salt Edge rejeté, ou ignoré parce que son client est inconnu ; limite atteinte (débit, nombre de connexions, de catégories ou de règles). Un refus de débit est écrit une fois par minute au plus pour un même client, pour qu'un client qui insiste ne remplisse pas le journal.
- **Journal des e-mails** : un e-mail abandonné parce que l'adresse du destinataire est illisible (type d'e-mail et identifiant de l'utilisateur seulement) ; il n'est pas repris.
- Conservation des journaux : 6 mois.

## §10. E-mails d'alerte (RG-ALE-08)

- Un e-mail n'est pas un canal sûr : il donne le type d'alerte et le nom de l'abonnement ou de la banque concerné, puis invite à ouvrir l'application. Il ne contient ni montant, ni libellé, ni lien de connexion automatique.
- Envoi par une file d'attente (Wolverine) : un échec d'envoi est repris, et n'empêche jamais l'alerte d'exister dans l'application.
- Domaine d'envoi protégé par SPF, DKIM et DMARC.

## §11. Données personnelles (RG-RGPD-01 à RG-RGPD-04)

| Donnée | Conservation |
|---|---|
| Profil, connexions, comptes, paiements, catégories, règles, abonnements | Tant que le compte existe ; compte supprimé après 24 mois sans connexion à l'application (RG-RGPD-04) |
| Alertes | 12 mois (RG-ALE-07) |
| Sauvegardes | 30 jours (RG-RGPD-03) |
| Journaux, événements de Keycloak | 6 mois (§9) |
| Messages en échec (file d'erreur de Wolverine), qui peuvent porter des données de paiement | 30 jours, et effacés à la suppression du compte |

- **Export** (RG-RGPD-01) : généré à la demande pour l'utilisateur authentifié, envoyé directement dans la réponse, jamais stocké sur le serveur.
- **Suppression** (RG-RGPD-02) : dans cet ordre, chaque étape étant reprise jusqu'à réussir : marquer la demande, révoquer et supprimer le client Salt Edge, supprimer les données de chaque module, supprimer le compte Keycloak, supprimer le profil en dernier.
- Contrats de traitement des données (DPA) avec Salt Edge et avec l'hébergeur ; registre des traitements ; analyse d'impact (AIPD) avant l'ouverture au public.
- Violation de données : notification à la CNIL sous 72 heures, et aux utilisateurs concernés si le risque est élevé.

## §12. Chaîne d'approvisionnement

- Versions de paquets centralisées et fichiers de verrouillage. Dependabot propose les mises à jour mineures et correctives ; une version majeure se fait comme une migration, avec tous les paquets liés à la fois. Dependabot ne met à jour qu'une partie des fichiers de verrouillage : sur ses demandes NuGet, un workflow les régénère tous, puis relance la CI. Ce workflow peut écrire dans le dépôt, mais il ne fait que restaurer les paquets et ne committe que ces fichiers.
- CI : audit NuGet bloquant à chaque restauration (paquets directs et indirects, toute gravité), analyse CodeQL, SBOM, realm Keycloak importé et relu, comptes rejoués dans un vrai Keycloak. L'image est analysée par Trivy (Ubuntu, .NET, paquets, secrets) : une faille grave ou critique qui a un correctif arrête la CI, les autres sont affichées. Le programme est contrôlé par son empreinte, et l'étape échoue s'il ne reconnaît plus le contenu de l'image. La CI repasse chaque semaine sans nouvel envoi, pour voir les failles publiées entre-temps dans les paquets et dans l'image.
- Actions GitHub épinglées par empreinte (SHA), pas par étiquette.
- Image Docker minimale (« chiseled »), exécutée sans droits root.

## §13. Tests de sécurité

| Quoi | Quand |
|---|---|
| Tests du MPD : RLS, droits, contraintes, déclencheurs (70 tests) | À chaque changement de schéma |
| Mutations volontaires du MPD : chacune doit faire échouer un test | À chaque changement de schéma |
| Course réelle sur les limites (connexions, catégories, règles), avec et sans verrou | À chaque changement de ces limites |
| Toutes les routes : sans jeton → 401 ; données d'un autre → 404, rien de modifié | Chaque phase, sur la vraie base |
| Jetons hostiles : `alg: none`, mauvais émetteur, mauvaise audience, expiré, signature modifiée | Phase 2 |
| Callbacks Salt Edge falsifiés, rejoués, visant la connexion d'un autre | Phase 3 |
| Parcours complet en mode production, en HTTPS réel | Chaque phase |

## §14. Liste de contrôle de fin d'étape

- [ ] Chaque nouvelle table a la RLS activée et forcée, une politique, et apparaît dans les tests du MPD.
- [ ] Aucune route ne prend l'identifiant de l'utilisateur ailleurs que dans le jeton.
- [ ] Toute entrée est validée avec les bornes de la base.
- [ ] Aucune donnée personnelle dans les journaux ni dans les e-mails.
- [ ] Les événements du journal de sécurité (§9) qui concernent l'étape sont écrits.
- [ ] Les secrets nouveaux sont dans les secrets utilisateur ou le gestionnaire de secrets, jamais dans le dépôt.
- [ ] Les tests du §13 qui concernent l'étape ont tourné, et l'attaque de l'étape est faite.
