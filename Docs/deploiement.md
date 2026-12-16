# Déploiement du backend

L'hébergeur n'est pas encore choisi (décision Q5 du plan). Ce document dit ce que l'API attend de son
environnement, quel que soit l'hébergeur.

## 1. Composants

| Composant | Rôle | Remarque |
|---|---|---|
| API WalletFlow | Image conteneur .NET 10, utilisateur non root | Port 8080 |
| PostgreSQL 18 | Données de tous les modules, outbox et files de Wolverine | Un schéma par module, RLS forcée |
| Keycloak 26 | Inscription, connexion, double authentification | Realm versionné : `keycloak/walletflow-realm.json` |
| Proxy inverse | TLS devant l'API et Keycloak ; limite par adresse IP des formulaires d'inscription (M6) | Exemple pour Keycloak : `keycloak/nginx-exemple.conf` |
| Serveur SMTP | E-mails d'alerte et d'inactivité | Domaine d'envoi protégé par SPF, DKIM et DMARC ([stratégie de sécurité](security-strategy.md), §10) |
| Salt Edge | Lecture des paiements bancaires | Contrat et DPA à signer avant la production |

## 2. Mise en service, dans l'ordre

1. **Base** : créer la base, puis appliquer les migrations avec l'outil de production :
   `WALLETFLOW_MIGRATIONS_CONNEXION="…" WalletFlow.Database appliquer`.
   La chaîne passe par une variable d'environnement, jamais par un argument. Le rôle utilisé crée les rôles et
   les schémas. `WalletFlow.Database verifier` renvoie 1 s'il manque un script.
2. **Rôles** : donner un mot de passe fort et le droit de connexion à `walletflow_api` et `walletflow_systeme`
   (`ALTER ROLE … WITH LOGIN PASSWORD …`). Le propriétaire du schéma ne sert qu'aux migrations.
3. **Keycloak** : générer le secret du client `walletflow-api-admin` (`openssl rand -hex 32`), le poser dans le
   gestionnaire de secrets, puis l'exposer à Keycloak dans `KC_ADMIN_CLIENT_SECRET` le temps de l'import.
   - Avant l'import : `keycloak/verifier-secret-avant-import.sh` doit réussir. Sans la variable, Keycloak
     enregistrerait comme secret le texte `${KC_ADMIN_CLIENT_SECRET}`, lisible dans le dépôt, et ce client
     gère tous les comptes.
   - Après l'import : `keycloak/verifier-secret-importe.sh https://<keycloak>` doit réussir. Un import ne
     remplace jamais un realm existant : si ce contrôle échoue, régénérer le secret dans la console.
   - SMTP de Keycloak (e-mails de vérification et de mot de passe oublié), par variables lues à l'import :
     `KC_SMTP_HOST`, `KC_SMTP_PORT` (587), `KC_SMTP_FROM`, `KC_SMTP_USER`, `KC_SMTP_PASSWORD` (secret),
     `KC_SMTP_STARTTLS` (`true`), `KC_SMTP_SSL` (`false`), `KC_SMTP_AUTH` (`true`). Sans elles, Keycloak exige
     STARTTLS et l'authentification : l'envoi échoue au lieu de partir en clair.
   - Les événements de connexion et d'administration sont enregistrés dans la base de Keycloak et gardés 6 mois
     (stratégie de sécurité, §9). Ils ne vont pas dans le journal du serveur, car ils contiennent l'adresse
     e-mail.
   - HTTPS : le realm l'exige pour toutes les adresses (`KC_SSL_REQUIRED`, `all` par défaut). Ne pas changer
     cette variable hors du poste de développement.
   - Application mobile : `KC_MOBILE_REDIRECT_URI` et `KC_MOBILE_LOGOUT_URI`. Dès qu'un domaine existe, y mettre
     un lien HTTPS revendiqué par l'application (App Links, Universal Links) plutôt que le schéma `walletflow://`
     (RFC 8252).
   - Mots de passe compromis : déposer une liste de mots de passe courants dans le dossier
     `data/password-blacklists` de Keycloak, puis ajouter `passwordBlacklist(<nom du fichier>)` à la politique de
     mot de passe du realm. Le realm versionné ne l'active pas, car la règle exige ce fichier sur le serveur.
   - Après l'import : `keycloak/verifier-realm.sh https://<keycloak>`, avec les variables de l'administrateur
     (`KC_BOOTSTRAP_ADMIN_USERNAME`, `KC_BOOTSTRAP_ADMIN_PASSWORD`) et `KC_ADMIN_CLIENT_SECRET`, relit les
     réglages de sécurité du realm (la CI fait le même contrôle).
   - Changer le realm : un import ne touche jamais un realm existant. Un changement du fichier versionné se
     reporte dans la console d'administration, puis `keycloak/verifier-realm.sh` le contrôle.
   - Placer Keycloak derrière le proxy inverse, qui limite les formulaires d'inscription et de mot de passe
     oublié par adresse IP (`keycloak/nginx-exemple.conf`), et démarrer Keycloak avec
     `--proxy-headers xforwarded`.
4. **Salt Edge** : déclarer l'adresse publique des callbacks (`…/v1/salt-edge/callbacks`), la clé publique de
   signature des requêtes et l'adresse de retour de l'application.
5. **API** : démarrer avec la configuration du §3. Elle refuse de démarrer si une option obligatoire manque
   ou est incohérente.
6. **Contrôles** : `/sante/vivant` répond dès que le processus tourne ; `/sante/pret` répond quand la base est
   joignable et a reçu la dernière migration que l'API attend.

## 3. Configuration de l'API

Les secrets viennent du gestionnaire de secrets de l'hébergeur (variables d'environnement, par exemple
`SaltEdge__Secret`), jamais du dépôt ni de l'image.

Hors développement, l'API refuse de démarrer sans `AllowedHosts` (noms publics de l'API, sans `*`),
`Proxy:Adresses` ou `Proxy:Reseaux`, `Keycloak:Autorite`, `Keycloak:ClientAdministration`,
`Keycloak:SecretAdministration`, `SaltEdge:AppId`, `SaltEdge:Secret`, `SaltEdge:CleCallbackPublique`,
`SaltEdge:AdresseCallbacks`, `Emails:Hote` et `Emails:Expediteur`. Une adresse en `.invalid` (valeur d'exemple)
est refusée.

| Clé | Rôle | Secret |
|---|---|---|
| `ConnectionStrings:WalletFlowApi` | Rôle `walletflow_api` (requêtes des utilisateurs, RLS) | Oui |
| `ConnectionStrings:WalletFlowSysteme` | Rôle `walletflow_systeme` (planification, purges) | Oui |
| `Persistance:ConnexionsMaxApi`, `Persistance:ConnexionsMaxSysteme` | Taille maximale des deux pools (40 et 10 par défaut) | Non |
| `Keycloak:Autorite`, `Keycloak:Audience` | Realm émetteur des jetons et audience exigée | Non |
| `Keycloak:ClientsAutorises` | Clients du realm dont l'API accepte les jetons (`azp`) ; `walletflow-mobile` par défaut | Non |
| `Keycloak:ClientAdministration`, `Keycloak:SecretAdministration` | Client de service qui supprime les comptes et vérifie qu'un compte existe avant de créer son profil : un secret erroné bloque les nouveaux utilisateurs (événement 2001) | Le secret |
| `SaltEdge:AppId`, `SaltEdge:Secret`, `SaltEdge:CleSignaturePrivee` | Accès à l'API Salt Edge | Oui |
| `SaltEdge:CleCallbackPublique`, `SaltEdge:AdresseCallbacks`, `SaltEdge:AdresseRetour` | Callbacks et retour vers l'application | Non |
| `Emails:Mode` | `Smtp` par défaut ; `Dossier` (fichiers locaux) est refusé hors développement | Non |
| `Emails:Hote`, `Emails:Port`, `Emails:Utilisateur`, `Emails:MotDePasse` | Serveur SMTP ; STARTTLS exigé, TLS direct sur le port 465 | Le mot de passe |
| `Emails:Expediteur`, `Emails:NomExpediteur` | Adresse d'envoi, sur le domaine protégé par SPF, DKIM et DMARC | Non |
| `Messagerie:ModeDurabilite` | `Balanced` dès deux instances, `Solo` pour une seule | Non |
| `Planification:Actif`, `Planification:Intervalle` | Tâches quotidiennes ; une seule instance exécute chaque tâche | Non |
| `AllowedHosts` | Noms d'hôte publics de l'API, séparés par `;` | Non |
| `Proxy:Adresses`, `Proxy:Reseaux` | Adresses exactes ou réseaux CIDR (`10.0.0.0/8`) du proxy inverse dont l'API croit les en-têtes `X-Forwarded-*` ; sans eux, tous les clients anonymes partagent la limite de débit de l'adresse du proxy | Non |
| `HTTPS_PORT` | Port HTTPS public (443) : une requête arrivée en HTTP est redirigée vers HTTPS | Non |
| `Cors:Origines` | Origines web autorisées (vide tant qu'il n'y a pas de client web) | Non |
| `Cgu:VersionCourante` | Version des CGU à accepter | Non |

## 4. Connexions à PostgreSQL

En production, les deux chaînes de connexion exigent le chiffrement et la vérification du serveur
(`SSL Mode=VerifyFull`). La base n'est jamais exposée sur Internet.

Chaque instance ouvre au plus `ConnexionsMaxApi + ConnexionsMaxSysteme` connexions (50 par défaut).
Il faut garder :

> instances × (ConnexionsMaxApi + ConnexionsMaxSysteme) + connexions de Keycloak + migrations + 3 réservées au superutilisateur ≤ `max_connections`

Avec le réglage par défaut de PostgreSQL (`max_connections = 100`), une seule instance tient. Pour deux
instances, monter `max_connections` (200, par exemple) ou réduire les pools.

Un pooler en mode transaction (PgBouncer) ne convient pas à l'API : Wolverine y tient des verrous
consultatifs de session pour répartir ses agents. Les verrous des modules (`pg_advisory_xact_lock`) et le
réglage de l'utilisateur courant (`set_config(…, true)`) sont, eux, limités à la transaction.

## 5. Image conteneur

L'image est construite par le SDK .NET, sans Dockerfile :
`dotnet publish src/Host/WalletFlow.Api -c Release -t:PublishContainer`.
Elle part de l'image `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra` : ni shell ni gestionnaire
de paquets. La variante `extra` est nécessaire : elle contient ICU et tzdata, sans lesquels l'API ne démarre pas
(dates en français, jours de Paris). L'image tourne sous l'utilisateur non root `app` et écoute sur le port 8080.
Elle ne contient pas `appsettings.Development.json`.

Le job `image` de la CI construit l'image, la démarre en production contre une base migrée et vérifie
l'utilisateur, les points de santé et le refus d'un appel sans jeton. Elle vérifie aussi qu'une option
obligatoire manquante empêche le démarrage.

Le code des gestionnaires de messages est généré d'avance par Wolverine
(`src/Host/WalletFlow.Api/Internal/Generated`) : en production, l'API le charge sans rien compiler. Après tout
changement d'un gestionnaire de messages, le régénérer depuis `src/Host/WalletFlow.Api` avec
`ASPNETCORE_ENVIRONMENT=Development dotnet run -- codegen write` (aucune base n'est nécessaire). La CI refuse
un code généré qui n'est pas à jour. Si la compilation échoue parce que le code généré ne correspond plus à un
gestionnaire modifié (signature changée), supprimer `Internal/Generated`, compiler, puis relancer
`codegen write` : sans compilation préalable, la commande reprendrait l'ancien binaire.

## 6. Exploitation

- **Journaux** : conservés 6 mois. Ils ne contiennent ni jeton, ni adresse e-mail, ni montant, ni libellé
  (stratégie de sécurité, §9). EF Core ne journalise pas les erreurs d'écriture
  (`Microsoft.EntityFrameworkCore.Update` au niveau `Critical`) : un refus attendu de la base (contrainte,
  conflit) devient une réponse 409, et une erreur inattendue est journalisée une fois, par l'API (événement
  1001) ou par Wolverine. Un e-mail abandonné pour une adresse illisible est journalisé (catégorie
  `WalletFlow.Emails`, événement 3101).
- **Failles de l'image** : quand l'étape Trivy du job `image` échoue, son tableau donne le paquet et la version
  corrigée. Pour un paquet NuGet, le mettre à jour ; pour Ubuntu ou .NET, relancer la CI, car chaque construction
  reprend la dernière image de base de Microsoft. Déployer ensuite la nouvelle image. La CI repasse seule
  chaque lundi (`ci-hebdomadaire.yml`) pour voir les failles publiées sans nouvel envoi, et un échec arrive par e-mail.
  Après 60 jours sans activité dans le dépôt, GitHub désactive ce passage : le réactiver dans l'onglet Actions.
- **Sauvegardes** : conservées 30 jours au plus, pour qu'une donnée supprimée disparaisse des sauvegardes
  dans ce délai (RG-RGPD-03).
- **Messages en échec** : après ses reprises, un message part dans la file d'erreur de Wolverine
  (`wolverine.wolverine_dead_letters`). La surveiller et rejouer après correction. Un message en échec est
  effacé au bout de 30 jours, et à la suppression du compte qu'il concerne (stratégie de sécurité, §11).
- **Tâches quotidiennes** : une exécution interrompue (arrêt, panne) ou en échec est reprise 15 minutes plus
  tard, par n'importe quelle instance.
- **Nouveaux utilisateurs refusés (503 `compte-non-verifiable`)** : l'API ne peut pas lire les comptes dans
  Keycloak (panne ou secret du client `walletflow-api-admin` erroné). Elle journalise l'événement 2001 ; à mettre
  sous alerte. Les utilisateurs qui ont déjà un profil ne sont pas touchés.
- **Événements de Keycloak** : connexions, échecs et actions d'administration se lisent dans la console de
  Keycloak (realm `walletflow`, Événements), pendant 6 mois.
- **Mises à jour du schéma** : appliquer les migrations avant de déployer une version de l'API qui en a
  besoin ; tant qu'il manque une migration, `/sante/pret` répond « non prêt ». Les scripts sont additifs et
  versionnés (ADR 0006).
