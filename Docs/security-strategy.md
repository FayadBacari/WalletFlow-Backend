# Stratégie de sécurité de WalletFlow

Ce document décrit comment WalletFlow se protège, en s'appuyant sur les règles de gestion (`gestion-rules.md`).

L'objectif est de fermer tous les axes d'attaque réalistes pour une application qui manipule des données financières, pour un projet de cette taille. La référence suivie est l'OWASP Top 10.


## 1. Ce qu'on protège et contre qui

**Ce qu'on protège :**
- les comptes des utilisateurs (accès, identité) ;
- leurs données financières (comptes, transactions, budgets, stratégies d'économies) ;
- l'accès en lecture à leurs comptes bancaires, que chacun autorise auprès de sa banque ;
- l'intégrité des montants (un budget ou une économie réalisée ne doit jamais devenir faux) ;
- la confiance dans les e-mails envoyés par WalletFlow.

**Contre qui :**
- des robots qui testent des mots de passe en masse ;
- un utilisateur curieux qui essaie de voir les données d'un autre ;
- quelqu'un qui envoie du contenu piégé (libellé, nom de catégorie, message au support) ;
- un compte administrateur compromis ;
- une fuite accidentelle (sauvegarde, journal, dépendance vulnérable).

### Carte des menaces

| Menace                                    | Exemple dans WalletFlow                                                      | Parade   |
|-------------------------------------------|------------------------------------------------------------------------------|----------|
| Mots de passe testés en masse             | Un robot essaie des milliers de couples e-mail / mot de passe                | §2 et §6 |
| Accès aux données d'un autre              | Changer `/categories/12` en `/categories/13` dans l'adresse                  | §4       |
| Injection SQL                             | La recherche par libellé                                                     | §5       |
| Script injecté (XSS)                      | Un libellé ou un message au support qui contient du code                     | §5       |
| Action forcée (CSRF)                      | Un site piégé qui change un budget ou supprime un compte                     | §6       |
| Vol de jeton                              | Un jeton d'accès ou de rafraîchissement récupéré                             | §3       |
| Détournement des liens envoyés par e-mail | Rejouer le lien du support qui désactive la double authentification          | §2       |
| Compte administrateur compromis           | Accès à tous les comptes utilisateurs                                        | §8       |
| Connexion bancaire détournée              | Un lien piégé fait autoriser l'accès à sa banque au profit d'un autre compte | §7 et §9 |
| Clé du prestataire bancaire volée         | La clé d'API, qui ouvre les données bancaires de tous les utilisateurs       | §7       |
| Fuite de données                          | Une base, une sauvegarde ou un journal exposé                                | §7       |
| Montants incohérents                      | Deux clics simultanés qui répondent deux fois à la même stratégie            | §5       |
| Dépendance vulnérable                     | Une bibliothèque avec une faille connue                                      | §10      |
| Faux e-mails au nom de WalletFlow         | Hameçonnage                                                                  | §9       |
| Spam et saturation                        | Le formulaire de support ouvert aux visiteurs                                | §6       |


## 2. Authentification

Keycloak (realm `walletflow`) inscrit, connecte, confirme les adresses, récupère les mots de passe, garde la double authentification, les codes de secours et le blocage. L'API ne voit jamais un mot de passe, sauf celui que le lien du support lui fait vérifier par Keycloak (plus bas), et ne garde rien de ces secrets.

### Mots de passe
- Politique du realm : au moins 12 caractères, dont une majuscule, une minuscule, un chiffre et un caractère spécial (règle de gestion, conforme à la recommandation de la CNIL), 128 au plus, sans caractère invisible, et ni l'adresse ni l'identifiant du compte.
- Keycloak garde le mot de passe haché avec Argon2, son algorithme par défaut. Il n'est jamais stocké en clair ni chiffré de façon réversible.
- Un mot de passe qui figure dans une fuite de données connue est refusé, comme le demande le NIST (SP 800-63B) : c'est la règle `passwordBlacklist` du realm, avec les 100 000 mots de passe les plus utilisés publiés par le NCSC britannique (`keycloak/password-blacklists/ncsc-100k.txt`), majuscules ignorées. Le mot de passe ne quitte jamais Keycloak pour cette vérification.
- Un mot de passe est comparé sous sa forme Unicode composée (NFC) : un « é » tapé ou collé sous sa forme décomposée donne le même mot de passe. Keycloak compare les mots de passe tels qu'il les reçoit ; le thème WalletFlow les met donc en NFC avant l'envoi de chaque formulaire de ses pages (`keycloak/themes/walletflow/login/resources/js/mot-de-passe-nfc.js`), et l'API fait de même pour le lien du support. Sans JavaScript, le navigateur envoie le mot de passe tel quel.

### Ne pas révéler quels comptes existent
- Connexion : le même message, que l'adresse existe ou non (règle de gestion).
- Mot de passe oublié : le même message, que l'adresse existe ou non.
- L'inscription de Keycloak dit qu'une adresse est déjà utilisée (risque R5) : une limite de débit au proxy freine ce sondage.
- Le changement d'adresse de Keycloak le dit aussi, mais seulement à un utilisateur connecté qui vient de confirmer son identité.
- Le lien du support et la demande de support d'un visiteur ne disent jamais si un compte existe.

### Blocage après échecs
- Le blocage est celui de Keycloak : 5 tentatives par compte, puis un blocage de 15 minutes, plus long à chaque nouveau blocage, sans dépasser 24 heures (règle de gestion).
- Il n'y a plus de lien de déblocage : le blocage se lève seul à la fin de son délai, ou par l'administrateur (§8).
- Le compteur d'échecs repart à zéro après une connexion réussie par mot de passe, ou après un an sans nouvel échec. Une connexion par passkey ne le change pas.
- Le blocage vise ce qui se devine, mots de passe et codes : pendant un blocage, une passkey permet encore d'entrer, sans lever le blocage. Une passkey ne se devine pas, et sert ainsi de secours si quelqu'un bloque un compte exprès. Une signature de passkey fausse est refusée, sans compter comme un échec.
- Ce blocage par compte est complété par une limitation par adresse IP (§6), qui arrête les robots avant qu'ils ne bloquent les comptes de vrais utilisateurs.

### Double authentification
- Elle se fait avec une **application d'authentification** (codes TOTP), chez Keycloak. Le code par e-mail n'est pas proposé : si la boîte mail était piratée, l'attaquant recevrait à la fois le lien de récupération et le code.
- À l'activation, Keycloak remet **12 codes de secours** à usage unique (décision D4). Sans eux, la perte du téléphone bloque le compte.
- Elle s'active chez Keycloak, par sa page ouverte avec `kc_action`. Elle se désactive par l'API (`DELETE /api/account/two-factor`), avec un jeton né d'une connexion de moins de 5 minutes : retirée par Keycloak seul, l'application partirait mais les codes de secours resteraient, et la réactivation n'en donnerait pas de nouveaux. L'action `delete_credential` de Keycloak est donc coupée. L'API retire les deux par son compte de service, puis envoie l'alerte, que Keycloak n'envoie pas pour un retrait par son API d'administration, et le journal note la désactivation. Des codes restés seuls sont retirés aussi.
- Seule l'application d'authentification fait demander un code à la connexion par mot de passe : des codes de secours restés seuls (l'action qui les donne doit rester ouverte, car l'activation enchaîne sur elle) ne font rien demander. L'API ne compte donc que l'application comme double authentification, et `keycloak/tests/test-realm.py` fige ce comportement.
- Les passkeys s'ajoutent chez Keycloak et se retirent par l'API (`DELETE /api/account/passkeys/{id}`), avec un jeton né d'une connexion de moins de 5 minutes. L'API ne retire qu'une passkey du compte : l'identifiant d'un autre moyen de connexion, ou d'un autre compte, répond 404. Le journal note chaque retrait.
- Si l'utilisateur a perdu son téléphone et ses codes de secours, seul l'administrateur peut faire envoyer à l'adresse du compte un lien qui désactive la double authentification (règle de gestion). Ce lien demande le mot de passe, et ne marche que si celui-ci n'a pas changé depuis au moins 7 jours, d'après la date que Keycloak en garde : un voleur de la boîte mail qui vient de réinitialiser le mot de passe ne peut pas s'en servir. Chaque essai du mot de passe compte avant sa vérification : après 5 mauvais mots de passe, le lien est annulé, et il faut en redemander un au support. Un voleur de la boîte mail ne peut donc pas essayer plus de 5 mots de passe par lien, même depuis plusieurs adresses IP à la fois. Le mot de passe est vérifié par Keycloak, sans code, et la session que cette vérification ouvre est fermée aussitôt. Puis Keycloak retire l'application d'authentification et les codes de secours, et ferme toutes les sessions du compte ; une alerte de sécurité part (§9).

### Liens envoyés par e-mail
Keycloak envoie lui-même ses liens : confirmation de l'adresse (24 heures), récupération du mot de passe (30 minutes, règle de gestion) et changement d'adresse (24 heures, envoyé à la nouvelle adresse après une nouvelle confirmation de l'identité ; un nouveau lien annule l'ancien). Le seul lien de l'API est celui du support, qui désactive la double authentification. Il suit ces règles :
- jeton aléatoire d'au moins 128 bits, généré par un générateur cryptographique ;
- seule son empreinte (SHA-256) est stockée en base, jamais le jeton lui-même ;
- usage unique, valable 24 heures, et invalidé dès qu'un nouveau lien est demandé pour le compte ;
- le lien ouvre une page qui demande le mot de passe : l'action n'a lieu qu'à l'envoi. Les antivirus de messagerie qui ouvrent les liens automatiquement ne le « consomment » pas, et la boîte mail seule ne suffit pas ;
- chaque essai du mot de passe compte avant sa vérification, et un lien n'en permet que 5 ;
- une adresse changée chez Keycloak annule le lien encore valable : il est parti vers l'ancienne.

### Actions sensibles
Télécharger ses données, supprimer son compte, désactiver la double authentification et retirer une passkey demandent un jeton né d'une connexion à Keycloak de moins de 5 minutes (`auth_time`) : le mot de passe, et le code si la double authentification est activée, ou une passkey (GR Compte, GR Suppression). Un jeton plus ancien, même rafraîchi, reçoit 401 avec la clé `reauthenticationRequired`. Keycloak redemande l'identité avant tout changement du mot de passe, de l'adresse, de la double authentification, des codes de secours ou des passkeys (`maxAuthAge` à 0).


## 3. Jetons de Keycloak

L'API n'a ni session ni cookie : l'application mobile se connecte par Keycloak (realm `walletflow`), et envoie son jeton d'accès dans l'en-tête `Authorization: Bearer` de chaque requête.
- Le jeton est vérifié par l'API : signature RS256 par une clé que Keycloak publie (relue quand une clé est inconnue), émetteur exact (`Keycloak:Issuer`, en HTTPS hors d'un Keycloak local de développement), audience `walletflow-api`, expiration avec 30 secondes de tolérance. Il doit être un jeton d'accès (`typ` vaut `Bearer`, pas un jeton d'identité ni de rafraîchissement), venir d'un client permis (`azp`, `walletflow-mobile` par défaut) et dire le moment de la connexion (`auth_time`). Sans `Keycloak:Issuer`, l'API refuse tout jeton.
- Le refus est toujours le même 401, sans détail ; il ne dit jamais quelle vérification a échoué.
- Un jeton d'accès dure 5 minutes. Keycloak ferme une session après 30 minutes d'inactivité (règle de gestion), et 12 heures après la connexion, même active (OWASP ASVS, niveau 2) : un jeton de rafraîchissement volé ne sert pas indéfiniment.
- Pendant les 30 jours d'une demande de suppression, un jeton né d'une connexion d'avant la demande est refusé, avec la clé `reauthenticationRequired` : un jeton volé ou rafraîchi ne rouvre pas le compte. Seule une nouvelle connexion annule la demande (GR Suppression). Passé les 30 jours, aucun jeton ne l'annule plus, même né d'une connexion plus récente : il reçoit 401 avec la clé `accountBeingErased`.
- **Installations** : la connexion passe par Keycloak, pas par l'API. Pour l'alerte « nouvel appareil », chaque requête porte donc l'identifiant d'installation de l'application (`X-Installation-Id`, un UUID qu'elle tire au hasard et garde), et doit être enregistrée pour le compte : sinon, 403 avec la clé `installationRequired`, sauf pour la création du profil et l'enregistrement lui-même (`PUT api/devices/{installationId}`). Même quelqu'un qui appelle l'API sans l'application, avec un mot de passe volé, doit donc enregistrer une installation, et l'alerte part, sauf pour la toute première installation du compte. La base ne garde que l'empreinte SHA-256 de l'installation et du compte : un identifiant copié d'un autre compte ne sert à rien. Un compte garde au plus 20 installations : une nouvelle de trop fait oublier la moins récemment utilisée. Chaque jour, les installations inutilisées depuis un an sont oubliées, sauf la plus récente de chaque compte : sans elle, la connexion suivante passerait pour la première, et l'alerte ne partirait pas. Deux enregistrements simultanés passent l'un après l'autre (contrôle du compte) : un seul est le premier. L'enregistrement est limité à 30 par heure et par compte.
- **Adresse** : Keycloak garde l'adresse, et fait confirmer une nouvelle adresse par un lien. L'API en garde une copie, pour ses e-mails : chaque jeton qui montre une autre adresse confirmée la recopie, et une tâche de nuit rattrape les comptes qui n'ouvrent pas l'application. Une adresse que les règles de l'API refusent laisse l'ancienne copie ; la tâche de nuit l'écrit alors dans le journal technique, avec l'identifiant Keycloak du compte, jamais l'adresse. L'ancienne adresse est prévenue, une seule fois même sous des requêtes simultanées, le lien du support parti vers elle ne marche plus, et le journal note le changement. La copie n'a pas de clé unique (deux comptes peuvent échanger leurs adresses) : la recherche de l'administrateur trouve donc un compte par l'adresse que Keycloak lui connaît, jamais par la copie.
- **Codes de secours** : Keycloak n'envoie pas l'alerte de connexion par code de secours, mais la garde dans ses événements (`credential_type` `recovery-authn-codes`). Toutes les 5 minutes, l'API lit ces connexions et envoie l'alerte. Le profil garde la connexion la plus récente déjà signalée : un second passage, une autre instance de l'API ou une connexion plus ancienne n'envoie rien de plus. Un passage relit depuis le dernier passage réussi, sans remonter plus de 7 jours ; le premier après un démarrage relit les 7 derniers jours, pour rattraper un arrêt de l'API. L'e-mail donne le moment de la connexion, même signalée en retard.
- **Tâche de nuit** : en un seul parcours des comptes de Keycloak, elle recopie les adresses (voir « Adresse »), efface chez Keycloak les inscriptions abandonnées après le clic sur le lien depuis 7 jours (adresse confirmée, mot de passe jamais choisi, aucun moyen de connexion, relues juste avant ; GR Auth), et efface les profils dont le compte Keycloak n'existe plus, par exemple effacé à la main dans la console de Keycloak. Un profil n'est effacé que s'il a plus d'un jour, s'il manque à la liste, et si Keycloak répond « inconnu » pour ce compte précis. Une liste vide n'efface rien, et au-delà de 10 profils absents en une nuit, aucun n'est effacé : c'est plus sûrement un Keycloak mal réglé (autre realm) qu'une vague d'effacements. Le journal technique le dit alors, comme une erreur. Chaque jour aussi, une inscription jamais confirmée est effacée chez Keycloak une heure après l'expiration de son lien.
- **Autres appareils** : après un changement ou une récupération du mot de passe chez Keycloak, ses autres sessions sont fermées. La page de Keycloak ne propose plus de case à décocher : le thème de WalletFlow envoie toujours la demande de déconnexion.
- L'API parle à Keycloak par son client confidentiel `walletflow-serveur`. Son compte de service n'a que trois rôles sur le realm `walletflow` : lire et gérer les utilisateurs (`view-users`, `manage-users`), et lire les événements (`view-events`), pour les connexions par code de secours et les blocages. Il n'a aucun droit sur les clients, les rôles ni le realm, et aucun sur les autres realms. Son jeton est gardé en mémoire jusqu'à 30 secondes avant son expiration.
- `walletflow-serveur` est le seul client qui accepte un mot de passe sans la page de Keycloak. Son parcours ne vérifie que l'adresse et le mot de passe, et ne sert qu'au lien du support (§2). Le client `admin-cli`, que Keycloak crée dans chaque realm, y est désactivé, comme les consoles de compte (`account`, `account-console`).
- Si Keycloak ne répond pas, ce qui a besoin de lui répond 503 : la création d'un profil, l'export, la désactivation de la double authentification, l'effacement d'un compte, le lien du support et l'administration. La lecture du profil répond quand même, sans l'état de la double authentification. La demande de suppression passe quand même ; si la fermeture des sessions chez Keycloak échoue, elle est notée dans le journal technique. Un jeton rafraîchi garde son `auth_time` : il reste refusé.
- Sur le téléphone, le jeton de rafraîchissement est stocké dans le trousseau sécurisé (Keychain sur iOS, Keystore sur Android), pas dans un stockage simple.


## 4. Contrôle d'accès

C'est **le risque numéro un** de WalletFlow : chaque utilisateur ne doit voir et modifier que ses propres données.

- L'identifiant de l'utilisateur vient **toujours du profil relié au compte Keycloak du jeton** (`sujet_keycloak`, lu en base à chaque requête), jamais d'un paramètre envoyé par l'application (adresse, formulaire, corps de requête).
- Un compte Keycloak sans profil WalletFlow n'atteint que la création de son profil (403 `profileRequired` partout ailleurs) : son adresse et sa confirmation viennent du jeton, jamais de la requête. Avant de créer le profil, l'API demande à Keycloak si le compte existe encore : un jeton survit jusqu'à 5 minutes à l'effacement de son compte, et ne doit pas recréer un profil vide (401).
- Chaque accès à une ressource vérifie qu'elle appartient à l'utilisateur connecté. Cela concerne les connexions bancaires, les comptes, les transactions, les catégories, les stratégies d'économies et les demandes de support.
- La vérification porte aussi sur **tous les identifiants d'une même requête**. Par exemple :
  - accepter une stratégie avec son budget vérifie que la stratégie **et** sa catégorie appartiennent à l'utilisateur ;
  - changer la catégorie d'une transaction vérifie que la transaction **et** la catégorie lui appartiennent.
- Une ressource qui appartient à quelqu'un d'autre renvoie « introuvable » (404), et non « interdit » (403), pour ne pas confirmer qu'elle existe.
- Seuls les champs prévus peuvent être modifiés (liste blanche). Un utilisateur ne doit jamais pouvoir modifier lui-même son rôle, l'état de confirmation de son e-mail ou son compteur de tentatives, en ajoutant un champ à sa requête.
- Le rôle administrateur est vérifié côté serveur sur chaque route d'administration. Masquer un bouton dans l'interface ne suffit pas.
- Les identifiants visibles dans les adresses sont des UUID plutôt que des numéros qui se suivent. Cela ne remplace pas les vérifications ci-dessus, mais rend les essais au hasard inutiles.
- Un test automatique vérifie, pour chaque route, qu'un utilisateur B ne peut ni lire ni modifier les données d'un utilisateur A.


## 5. Données entrantes et intégrité

### Validation
Toute donnée est validée **côté serveur**, même si l'interface la valide déjà. Les données reçues du prestataire bancaire sont validées de la même façon.

| Donnée                                | Règle                                                                                                        |
|---------------------------------------|--------------------------------------------------------------------------------------------------------------|
| Montant                               | Nombre entier en **centimes** (jamais de nombre à virgule), au plus 1 000 000 000 centimes en valeur absolue |
| Montant d'une transaction             | Jamais nul                                                                                                   |
| Libellé de transaction                | 1 à 255 caractères                                                                                           |
| Nom de compte ou de catégorie         | 1 à 50 caractères                                                                                            |
| Date d'une transaction                | À partir du 01/01/2000                                                                                       |
| Adresse e-mail                        | Format valide, 254 caractères au plus                                                                        |
| Message au support ou réponse         | 1 à 5 000 caractères, sans caractère invisible autre que le retour à la ligne                                |

### Injections
- **SQL** : uniquement des requêtes paramétrées ou un ORM, jamais de requête construite en collant des morceaux de texte. Pour la recherche par libellé, les caractères spéciaux `%` et `_` saisis par l'utilisateur sont neutralisés.
- **Scripts (XSS)** : les libellés et les noms de comptes reçus de la banque, les noms de catégories, et les messages au support sont du contenu non fiable.
  - Ils sont toujours affichés comme du texte, grâce à l'échappement automatique du framework.
  - On n'injecte jamais de HTML brut (`innerHTML`, `v-html`, `dangerouslySetInnerHTML`…).
  - Les infobulles des graphiques sont configurées en texte et non en HTML : beaucoup de bibliothèques de graphiques acceptent le HTML par défaut.

### Intégrité des montants
- Une stratégie d'économies ne reçoit qu'une seule réponse, même en cas de double clic. La réponse écrit le verrou des stratégies de l'utilisateur en vérifiant sa version : de deux réponses lancées en même temps, la seconde échoue, relit, et trouve la stratégie déjà répondue. Les autres écritures du compte, comme une connexion, ne gênent pas ce verrou.
- Le budget proposé est calculé **par le serveur**, jamais reçu du navigateur : la requête dit seulement s'il faut le fixer. L'acceptation et le nouveau budget s'enregistrent ensemble, ou rien.
- Le calcul du mois écrit le même verrou : il n'a lieu qu'une fois par mois. Une économie réalisée n'est mesurée qu'une fois par stratégie et par mois, ce que garantit la clé primaire de sa table, et va de 0 à l'économie de la stratégie : une mesure ne retire jamais rien.

### Export de données
- L'export est un fichier JSON. Il ne contient aucun secret : ni jeton, ni installation, ni identifiant chez Keycloak ou chez le prestataire bancaire. Il ne contient pas non plus le journal de sécurité, qui peut garder l'adresse IP d'un inconnu.
- L'export se télécharge directement depuis l'application. Il n'est jamais envoyé par e-mail.
- Il demande une connexion à Keycloak de moins de 5 minutes (§2), et compte 3 essais par heure et par utilisateur, bons ou mauvais.


## 6. Protection des requêtes

### Limitation de débit
Les valeurs ci-dessous sont des points de départ, à ajuster selon l'usage réel.

| Point d'entrée                                         | Limite                                                                                   |
|--------------------------------------------------------|------------------------------------------------------------------------------------------|
| Connexion (Keycloak)                                   | 5 tentatives par compte, puis blocage (§2) ; limite par adresse IP au proxy              |
| Création du profil                                     | 30 par heure et par adresse IP                                                           |
| Enregistrement d'une installation                      | 30 par heure et par utilisateur                                                          |
| Désactivation de la double auth. et retrait de passkey | 10 par heure et par adresse IP, ensemble                                                 |
| Lien de désactivation de la double auth.               | 10 essais par heure et par adresse IP, 5 essais du mot de passe par lien                 |
| Suppression du compte                                  | 10 par heure et par adresse IP                                                           |
| Formulaire de support (visiteur)                       | 3 par heure et par adresse IP                                                            |
| Demande de support (utilisateur)                       | 10 sur 24 heures glissantes, par utilisateur                                             |
| Téléchargement des données                             | 3 essais par heure et par utilisateur, bons ou mauvais                                   |
| Mise à jour des comptes                                | 1 par minute et par utilisateur                                                          |
| Recherche, graphiques et stratégies d'économies        | 60 par minute et par utilisateur, toutes ces lectures ensemble                           |
| Banque : liste, connexion, renouvellement, déconnexion | 20 par heure et par utilisateur, toutes ensemble                                         |
| Toutes les requêtes                                    | 600 par minute et par adresse IP, en plus des limites ci-dessus                          |

Au-delà de la limite, le serveur répond « trop de requêtes » (429), avec le délai après lequel réessayer (`Retry-After`).

Chaque limite compte dans une fenêtre glissante : à cheval sur deux fenêtres, personne ne passe le double. Les limites des routes et des actions sont gardées en base : toutes les instances de l'API partagent leurs compteurs, et un redémarrage ne les remet pas à zéro. La base ne garde que l'empreinte SHA-256 de la limite et de ce qu'elle compte, jamais l'adresse IP. Une limite par adresse IP refuse avant toute vérification du jeton ; une limite par utilisateur suit l'utilisateur, même connecté sur plusieurs appareils. La limite de toutes les requêtes, elle, est gardée en mémoire par chaque instance, et passe avant toute lecture de la base.

La recherche des opérations donne 200 pages de 50 lignes au plus, et son total s'arrête à 10 001 : une page plus loin, ou un total complet, ferait parcourir à la base des centaines de milliers de lignes à chaque lecture. La mise à jour des comptes demandée par l'utilisateur laisse 40 secondes en tout aux lectures de la banque : une banque lente garde son dernier solde, et la tâche de fond la mettra à jour.

Une adresse IPv6 compte pour tout son bloc /64 : un abonné en reçoit un entier, et pourrait changer d'adresse à chaque requête pour échapper aux limites. Une adresse IPv4 vue en IPv6 redevient une adresse IPv4.

Derrière un proxy inverse, l'adresse du client et le protocole d'origine ne sont lus dans les en-têtes `X-Forwarded-For` et `X-Forwarded-Proto` que si la requête vient d'un proxy déclaré (réglage `ReverseProxy` : des adresses ou des réseaux) ou de la même machine. Sinon, n'importe qui choisirait l'adresse sous laquelle il est compté par les limites et noté au journal. Une déclaration illisible empêche le serveur de démarrer.

Un utilisateur a au plus 100 catégories, les 8 par défaut comprises : un script ne peut pas remplir la base en créant des catégories sans fin.

Une période de graphique couvre au plus 10 ans : une requête ne peut pas faire calculer des milliers de mois.

### Requêtes abandonnées
Une requête abandonnée par son client, ou interrompue par l'arrêt du serveur, arrête son travail : lectures en base, calculs et appels aux prestataires. Seules vont jusqu'au bout les écritures qui ne doivent pas se perdre : le journal de sécurité, les essais comptés sur le lien du support, et ce qui suit un effet déjà produit chez un prestataire ou un e-mail déjà parti. L'arrêt du serveur n'est pas noté comme une panne des tâches de fond.

### Actions forcées (CSRF)
- L'API n'a ni cookie ni session : chaque requête d'un utilisateur porte son jeton dans l'en-tête `Authorization`, qu'un navigateur ne joint jamais de lui-même. Un site piégé ne peut donc agir au nom de personne, et il n'y a pas de jeton anti-CSRF.
- Les deux routes publiques (le lien du support et la demande de support d'un visiteur) n'agissent au nom de personne, et n'acceptent que du JSON, qu'un site piégé ne peut pas envoyer sans autorisation.
- L'adresse d'un compte cherché par l'administrateur passe dans le corps de la requête, jamais dans son adresse (§7).
- Aucune requête `GET` ne modifie de données. Les stratégies d'économies, par exemple, sont calculées et mesurées par la tâche horaire, jamais par leur lecture.

### Origines (CORS)
- Si l'interface et le serveur sont sur le même domaine, aucune règle CORS n'est nécessaire.
- Sinon, seule l'origine exacte de l'interface est autorisée, jamais `*`.
- En production, le serveur ne répond qu'aux noms du site (réglage `AllowedHosts`) : une requête sous un autre nom est refusée.

### En-têtes de sécurité

| En-tête                        | Valeur                                                                                                                  |
|--------------------------------|-------------------------------------------------------------------------------------------------------------------------|
| `Strict-Transport-Security`    | `max-age=31536000; includeSubDomains`                                                                                   |
| `Content-Security-Policy`      | `default-src 'self'; script-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'` |
| `X-Content-Type-Options`       | `nosniff`                                                                                                               |
| `Referrer-Policy`              | `strict-origin-when-cross-origin`                                                                                       |
| `Permissions-Policy`           | `camera=(), microphone=(), geolocation=()`                                                                              |
| `Cross-Origin-Resource-Policy` | `same-origin`                                                                                                           |
| `Cache-Control`                | `no-store`                                                                                                              |

Aucune réponse n'est gardée par un navigateur ou un intermédiaire : toutes contiennent des données personnelles, des données financières, un jeton ou une erreur. Les réponses ne nomment pas non plus le serveur web : aucun en-tête `Server`.

Si une bibliothèque (de graphiques, par exemple) a besoin de styles en ligne, on peut ajouter `style-src 'self' 'unsafe-inline'`. C'est acceptable pour les styles, mais jamais pour les scripts.

### Scripts tiers
Aucun script tiers (publicité, traceur, outil d'analyse externe) sur les pages où l'utilisateur est connecté : chacun d'eux pourrait lire ses données financières. Les bibliothèques sont hébergées avec l'application, pas chargées depuis un CDN.


## 7. Protection des données

### Minimisation
- WalletFlow n'enregistre **ni IBAN ni numéro de compte**, même si le prestataire les fournit : un compte n'a besoin que de son nom et de son solde. Une donnée qu'on ne stocke pas ne peut pas fuiter.
- WalletFlow ne voit jamais les identifiants ni le mot de passe de la banque : l'utilisateur s'identifie sur la page de sa banque (règle de gestion).
- Une alerte envoyée n'est gardée que pour ne pas l'envoyer deux fois : une alerte de budget ou de stratégie est effacée deux mois après son mois, une alerte de connexion bancaire part avec la connexion.
- Une demande de la file d'e-mails est effacée dès que l'e-mail est parti, ou après son dernier essai raté.
- Une demande de support est effacée un an après son envoi, avec ses réponses (règle de gestion).
- Ce qui attend en base n'est gardé que le temps de son attente, puis effacé par une tâche horaire : une autorisation bancaire commencée (15 minutes). Les essais comptés par les limites ne gardent qu'une empreinte, effacée après un jour (§6).
- Une inscription chez Keycloak jamais confirmée est effacée chez Keycloak 25 heures après sa création : son lien de confirmation dure 24 heures. Chaque compte est relu juste avant son effacement, et un passage en efface 500 au plus.

### Connexion bancaire
- Le prestataire, Enable Banking, est enregistré auprès de l'autorité financière finlandaise pour lire les comptes (DSP2), et établi dans l'Union européenne. Il est responsable de ses propres traitements, et non sous-traitant : l'utilisateur accepte ses conditions et lui donne son consentement (registre des traitements, §2). Ses conditions gratuites ne couvrent que l'usage personnel du titulaire du compte développeur : ouvrir WalletFlow au public demande un contrat écrit avec lui.
- Seul l'accès en lecture est demandé : WalletFlow ne peut lancer ni virement ni paiement (règle de gestion).
- La connexion se lance toujours depuis WalletFlow. Au retour de la banque, un paramètre `state` aléatoire, à usage unique et lié au compte qui a lancé la connexion, est vérifié, et l'adresse de retour est fixe. Présenté par un autre compte, le `state` est refusé et oublié : un lien piégé ne peut plus servir à son auteur.
- Une panne imprévue après l'ouverture de la session chez le prestataire, comme une base qui ne répond plus, fait révoquer cette session avant que la panne remonte : aucune session ne reste ouverte chez le prestataire sans que WalletFlow la garde.
- Un refus de l'identité de WalletFlow par le prestataire (401 ou 403, clé ou jeton mal configuré) compte comme une panne, jamais comme un refus de l'utilisateur. Une réponse du prestataire fait 8 Mo au plus, et une banque qui accorde moins d'un jour d'autorisation n'est pas proposée.
- La clé d'API du prestataire reste sur le serveur, avec les autres secrets. Elle n'est jamais intégrée à l'application mobile.
- Si le prestataire fournit un jeton d'accès pour chaque utilisateur, ce jeton est chiffré en base, comme le secret de double authentification.
- Le prestataire n'appelle jamais WalletFlow (aucun webhook) : WalletFlow lit lui-même les comptes. Aucune route publique ne lui est ouverte.
- Les données reçues sont validées comme des données saisies (§5).
- Déconnecter une banque supprime ses comptes et leurs transactions, et révoque l'autorisation chez le prestataire (règle de gestion).

### Chiffrement
- **En transit** : HTTPS partout (TLS 1.2 minimum), avec redirection automatique de HTTP vers HTTPS. Si la redirection ne peut pas se faire, une requête en HTTP simple vers une route de l'API est refusée (400) ; seuls les points de santé répondent en HTTP, pour l'hébergeur.
- **Au repos** : base de données et sauvegardes sur des disques chiffrés par l'hébergeur. Les sauvegardes sont en plus chiffrées avant d'être envoyées.
- **Champ par champ** : seul le jeton d'accès du prestataire, s'il y en a un, serait chiffré individuellement ; les secrets de double authentification sont chez Keycloak. Chiffrer chaque montant ou chaque libellé compliquerait beaucoup l'application pour un gain faible.

### Hébergement et base de données
- Hébergement dans l'Union européenne.
- La base de données n'est pas accessible depuis internet, seulement depuis le serveur de l'application.
- L'application se connecte à la base avec un utilisateur aux droits limités : il peut lire et écrire les données, mais pas supprimer des tables ni administrer la base.

### Secrets
- Les clés, mots de passe de base de données et clés d'API sont dans des variables d'environnement ou un gestionnaire de secrets, **jamais dans le code** ni dans Git.
- Le fichier `.env` est ignoré par Git.
- Chaque environnement (développement, production) a ses propres secrets.
- Le secret du client `walletflow-serveur` de Keycloak (`Keycloak:AdminClientSecret`) en fait partie : il permet de lire, débloquer et effacer les comptes du realm. Hors développement, l'API refuse de démarrer sans lui. En production, ce secret partagé laisse la place à un jeton signé (`private_key_jwt`) : l'API signe chaque demande de jeton avec une clé privée gardée dans le gestionnaire de secrets, et Keycloak ne connaît que la clé publique, qui ne permet rien si elle fuit. Décidé le 4 décembre 2026, fait dans l'étape « Keycloak de production ».
- En cas de doute sur une fuite, tous les secrets sont changés.

### Sauvegardes
- Une sauvegarde par jour, conservée 30 jours.
- La restauration est testée avant la mise en production, puis une fois par trimestre. Une sauvegarde jamais testée n'est pas une sauvegarde.
- La sauvegarde est chiffrée au fil de sa lecture, avec le certificat public des sauvegardes (CMS, AES-256-GCM) : elle n'existe jamais en clair sur le disque. Le serveur n'a que ce certificat : il chiffre, mais ne peut pas déchiffrer. La clé privée reste hors du serveur, protégée par une phrase secrète, et n'est apportée que le temps d'une restauration (scripts de `database/backup`).
- La clé privée du prestataire bancaire est gardée à part, dans le gestionnaire de secrets, jamais avec les sauvegardes. Les comptes, leurs mots de passe et leur double authentification sont chez Keycloak, dans sa propre base, que les scripts de sauvegarde de WalletFlow ne sauvegardent pas.
- Une restauration se fait toujours dans une base neuve, jamais par-dessus la base en service, et en une seule transaction. Un fichier modifié, même d'un seul bit, est refusé avant toute restauration.
- Restaurer une sauvegarde ancienne ne ressuscite pas durablement un compte effacé depuis : sa demande de suppression y figure, et la tâche horaire de l'API l'efface de nouveau.
- L'intégration continue fait l'aller-retour complet à chaque envoi : sauvegarde, restauration dans une base neuve, comparaison avec la source et tests SQL, puis chaque refus de la restauration.

### Suppression de compte
- Pendant les 30 jours de délai (règle de gestion), le compte est inaccessible, sauf pour annuler la suppression : la demande ferme toutes ses sessions chez Keycloak et annule ses liens en attente, et seule une nouvelle connexion le rouvre, en annulant la suppression. La récupération du mot de passe reste possible chez Keycloak, pour pouvoir revenir. Les tâches de fond ne touchent plus au compte.
- Dès la demande, l'autorisation donnée à la banque est révoquée chez le prestataire (règle de gestion).
- Si le prestataire ne répond pas, la demande est acceptée quand même : la révocation est réessayée en arrière-plan, puis une dernière fois avant l'effacement. Une connexion qui annule la suppression arrête ces essais : la banque reste connectée.
- Passé ce délai, sont effacés : l'utilisateur, ses connexions bancaires, ses comptes bancaires et leurs transactions, ses catégories et ses règles de classement, ses stratégies d'économies et leurs économies réalisées, ses préférences d'alerte, ses alertes envoyées, ses e-mails en attente, ses demandes de support et leurs réponses, ses appareils, ses jetons et ses codes de secours. Dans le journal de sécurité, ses événements restent, mais sans son identifiant ni son adresse IP, et les actions d'un administrateur sur son compte ne le désignent plus.
- Une connexion qui annule la suppression est notée au journal, avec l'e-mail qui la confirme.
- À l'effacement, l'identité du compte est effacée chez Keycloak d'abord : si Keycloak ne répond pas, rien n'est effacé en base, et la tâche horaire réessaie. Dans l'autre ordre, l'identité pourrait rester chez Keycloak, avec l'adresse, après l'effacement des données.
- Les événements de Keycloak (connexions, échecs, blocages, changements d'adresse, avec l'adresse e-mail et l'adresse IP) ne sont pas effacés avec le compte : Keycloak ne sait effacer que tous les événements du realm à la fois. Ils disparaissent un an après leur date (`eventsExpiration` et `adminEventsExpiration` du realm), la durée du journal de sécurité (§11). C'est la règle de gestion, et c'est à indiquer dans la politique de confidentialité.
- Cet ordre laisse quelques millisecondes où le profil existe encore en base alors que son compte Keycloak est déjà effacé. Deux règles ferment cette fenêtre : passé les 30 jours, aucun jeton n'annule plus la demande (401 `accountBeingErased`), même né juste avant l'effacement chez Keycloak ; et la création d'un profil vérifie chez Keycloak que le compte existe encore. Enfin, un compte Keycloak n'est effacé qu'une minute après ses 30 jours, pour qu'une requête commencée juste avant l'échéance finisse d'annuler la demande avant que son identité disparaisse. Un compte de l'API, sans Keycloak, peut encore annuler par une connexion jusqu'au passage de la tâche horaire.
- Les données disparaissent des sauvegardes au plus tard 30 jours plus tard, quand la dernière sauvegarde qui les contient expire. C'est à indiquer dans la politique de confidentialité.

### Journaux
Les journaux techniques ne contiennent jamais de mot de passe, de jeton, de code de double authentification, de montant ni de libellé. Ils désignent l'utilisateur par son identifiant, pas par son adresse e-mail. Ils s'écrivent en JSON, un message par ligne, à l'heure UTC, avec l'identifiant de la requête (TraceId) : toutes les lignes d'une même panne se retrouvent ensemble. Cet identifiant ne part jamais dans les réponses.


## 8. Administration et support

- L'administrateur **ne voit ni les comptes, ni les transactions, ni les soldes** des utilisateurs. Il voit uniquement :
  - l'adresse e-mail ;
  - l'état du compte (actif, bloqué chez Keycloak, en cours de suppression), et si la double authentification est activée chez Keycloak ;
  - les demandes de support ;
  - des statistiques globales et anonymes : les profils par état, les inscriptions Keycloak non confirmées, les blocages des 30 derniers jours chez Keycloak, les connexions bancaires actives et les demandes de support par état, sans aucun chiffre sur l'argent.
- L'administrateur retrouve un compte par son adresse exacte : il ne peut pas parcourir la liste des utilisateurs.
- L'administrateur doit avoir activé la double authentification : sans elle, les routes d'administration répondent « interdit » (403). Un utilisateur qui n'est pas administrateur reçoit aussi « interdit », et son essai est noté comme un accès refusé. Un administrateur sans double authentification n'est pas noté. Le rôle est relu en base, et la double authentification chez Keycloak, à chaque requête.
- Le jeton doit aussi venir d'une connexion plus récente que l'activation de la double authentification (`auth_time` comparé à la date de l'application chez Keycloak, à la seconde près) : sinon 401 avec la clé `reauthenticationRequired`, sans rien noter. Keycloak demande le code à chaque connexion par mot de passe dès qu'elle est activée, et une passkey est déjà une preuve forte : une connexion plus récente s'est donc faite avec l'un ou l'autre. Une session ouverte avec le mot de passe seul avant l'activation, par exemple sur un autre appareil, ne sert plus à l'administration (décision du 4 décembre 2026, à la place de l'`acr` des jetons).
- L'administrateur peut débloquer un compte, et faire envoyer à l'adresse du compte le lien qui désactive la double authentification (§2), sans voir ce lien ni le mot de passe. Il ne peut pas le faire envoyer si le mot de passe a changé il y a moins de 7 jours : il en est prévenu, et la règle est vérifiée de nouveau quand le lien sert. Il ne peut ni changer le mot de passe ou l'e-mail d'un utilisateur, ni se connecter à sa place.
- Le blocage, la double authentification et la date du mot de passe sont lus chez Keycloak, à chaque requête ; le déblocage lève le blocage chez Keycloak. L'administrateur doit y avoir activé la double authentification ; son rôle reste en base. Un compte Keycloak qui ne s'est jamais connecté à l'application, donc sans profil WalletFlow, est trouvé par la recherche comme une inscription : son adresse, si elle est confirmée, et la date de l'inscription. L'administrateur peut l'effacer chez Keycloak, par exemple à la demande de la personne ; un compte qui a un profil ne s'efface pas ainsi (409), seule sa propre demande de suppression l'efface. L'effacement est noté au journal, sans compte visé : il n'y a pas de profil à viser.
- Dans les statistiques, les inscriptions non confirmées sont celles de Keycloak, qui n'ont pas encore de profil. Les comptes bloqués en ce moment ne sont pas comptés : Keycloak ne donne pas leur nombre. Les blocages des 30 derniers jours sont les événements de blocage de Keycloak (`view-events`).
- Un compte administrateur ne se crée pas depuis l'application. Seul le responsable du projet attribue ou retire le rôle, avec la fonction `fn_changer_role` de la base, lancée sur le serveur avec le compte administrateur de PostgreSQL, à un profil créé par l'application. Le changement est écrit au journal (§11). La fonction refuse une adresse que portent plusieurs comptes confirmés : la copie de l'adresse d'un profil Keycloak n'est pas unique, et deviner le compte pourrait donner le rôle à quelqu'un d'autre. Ses règles sont testées avec le compte administrateur, par `database/tests/test-migrations.sh`.
- Chaque action d'un administrateur qui change quelque chose, et chaque recherche d'un compte, même sans résultat, est enregistrée dans le journal, avec le compte qu'elle vise (§11). Lire les demandes et les statistiques n'y est pas noté. Un déblocage par l'administrateur est noté deux fois : le déblocage du compte et l'action de l'administrateur.
- Les messages au support, surtout ceux des visiteurs, sont du contenu non fiable. Ils sont affichés comme du texte dans l'interface d'administration (§5) : un script caché dans un message viserait directement l'administrateur.


## 9. E-mails et notifications

- Le domaine d'envoi est configuré avec **SPF, DKIM et DMARC**. Il devient alors beaucoup plus difficile d'envoyer de faux e-mails au nom de WalletFlow.
- Les e-mails ne contiennent jamais de mot de passe, ni de solde, ni de liste de transactions.
- Les liens pointent uniquement vers le domaine de WalletFlow, en HTTPS.
- L'e-mail qui rappelle de renouveler l'autorisation bancaire ne contient aucun lien vers une banque : il invite seulement à ouvrir WalletFlow. Un e-mail qui propose de reconnecter sa banque en un clic est exactement ce qu'imiterait un hameçonnage.
- Chaque e-mail de sécurité de l'API (connexion depuis un nouvel appareil, changement d'adresse, désactivation de la double authentification, utilisation d'un code de secours, annulation d'une suppression) indique quoi faire si ce n'est pas l'utilisateur qui a agi. Keycloak envoie lui-même les siens (mot de passe changé, blocage). Quand il invite à écrire au support, il donne le lien de la page de support.
- L'e-mail qui prévient l'ancienne adresse ne cite pas la nouvelle, et invite à écrire au support, avec le lien de la page de support, si ce n'est pas l'utilisateur qui a agi.
- Une réponse du support part par e-mail avec son texte, à l'adresse du compte ou à l'adresse de contact du visiteur (règle de gestion). Elle part en texte brut : un message piégé qu'elle citerait ne devient pas du HTML.
- La demande de suppression, son annulation et l'effacement sont confirmés par e-mail (règle de gestion). L'e-mail d'effacement garde l'adresse du compte effacé jusqu'à son envoi, et rien d'autre.
- Le contenu des notifications sur téléphone reste général (par exemple « Ton budget Loisirs est presque atteint ») : il peut s'afficher sur un écran verrouillé.
- Une alerte ne cite aucun montant, par e-mail comme sur le téléphone (règle de gestion).
- Tant que l'application mobile n'existe pas, toutes les alertes partent par e-mail (règle de gestion).
- En développement seulement, les e-mails sont écrits dans un dossier local, ignoré par Git, même si un serveur SMTP est configuré. Ailleurs, aucun e-mail n'est jamais écrit sur le disque : leurs liens ouvrent un compte. Ils partent par le serveur SMTP d'un prestataire hébergé dans l'Union européenne, lié à WalletFlow par un contrat de sous-traitance. Sans réglages SMTP complets, le serveur refuse de démarrer hors du développement.
- La connexion au serveur SMTP est toujours chiffrée, en TLS 1.2 au moins : dès la connexion sur le port 465, par STARTTLS sur les autres. Un serveur qui ne propose pas STARTTLS, ou dont le certificat n'est pas reconnu, est refusé avant que le mot de passe du compte d'envoi parte. Ce mot de passe est un secret, comme les autres (§7).
- La file d'e-mails est gardée en base, pour qu'un redémarrage du serveur ne perde rien. Elle ne contient aucun secret : chaque lien est créé au moment de l'envoi. Un e-mail part en 5 essais au plus : après un échec, l'essai suivant attend 1 min, 5 min, 30 min, puis 2 h. Le dernier échec est noté dans le journal technique. Les limites du §6 bornent ce qu'un visiteur peut y mettre.


## 10. Développement et dépendances

- Le fichier de verrouillage des dépendances de chaque projet (`packages.lock.json`, de NuGet) est versionné, et la restauration refuse toute autre version des paquets. Les images de base du Dockerfile sont désignées par leur empreinte.
- Les dépendances sont analysées automatiquement (Dependabot, Renovate ou l'audit du gestionnaire de paquets). Une faille critique est corrigée dans la semaine.
- Un outil de détection de secrets (par exemple gitleaks) tourne avant chaque commit ou dans l'intégration continue.
- Un outil d'analyse du code (par exemple CodeQL) cherche les failles à chaque envoi, dans l'intégration continue. Une alerte est corrigée, ou expliquée si c'est une fausse alerte, avant la mise en production.
- L'image Docker est scannée par Trivy : une faille haute ou critique qui a un correctif arrête l'intégration continue, et celles qui n'en ont pas encore sont listées dans son journal, pour être suivies. L'image de Keycloak passe le même contrôle. Une de ses failles que Keycloak n'a pas encore corrigée dans une image publiée peut être écartée pour un temps limité, avec sa raison et sa date de fin, dans `.github/keycloak.trivyignore` ; elle reste listée à chaque passage. L'API en marche est attaquée par OWASP ZAP, à chaque envoi dans l'intégration continue, avec le jeton d'un administrateur jetable d'un Keycloak de test en HTTPS, renouvelé pendant toute l'attaque. Une alerte est corrigée, ou écartée avec sa raison si c'est une fausse alerte, avant la mise en production.
- Les données de production ne sont jamais copiées en développement : on utilise de fausses données.
- En production, le mode débogage est désactivé. Les erreurs affichées à l'utilisateur restent génériques ; le détail ne va que dans les journaux.
- Chaque modification de l'authentification ou du contrôle d'accès est relue en vérifiant les §2 à §4.

### Application mobile
- Le jeton de rafraîchissement est stocké dans le trousseau sécurisé du téléphone (Keychain sur iOS, Keystore sur Android), pas dans un stockage simple.
- Aucun secret n'est intégré dans l'application : tout ce qui est dans l'application peut être extrait.
- Le serveur applique exactement les mêmes contrôles qu'en version web.


## 11. Journalisation et détection

**Événements enregistrés :**
- déblocages par l'administrateur ; les connexions, blocages, récupérations et changements de mot de passe sont dans les événements de Keycloak ;
- changements d'adresse e-mail recopiés de Keycloak, désactivation de la double authentification et retrait d'une passkey ;
- connexions, renouvellements et déconnexions d'une banque ;
- exports de données, demandes de suppression et suppressions annulées par une connexion ;
- actions des administrateurs, avec le compte qu'elles visent, et attribution ou retrait du rôle d'administrateur ;
- tentatives d'accès à une ressource d'un autre utilisateur. Seule exception, une passkey : son identifiant est chez Keycloak, qui ne dit pas à quel compte il appartient. Celui d'un autre compte reçoit le même 404 qu'un identifiant inconnu et ne retire rien, mais il n'est pas noté.

Pour chaque événement, le journal note la date, l'identifiant de l'utilisateur, l'adresse IP, l'événement et son résultat ; pour une action d'un administrateur, aussi le compte qu'elle vise.

**Conservation** : 1 an, dans la fourchette de 6 mois à 1 an que recommande la CNIL. Chaque jour, les événements plus anciens sont effacés par une fonction de la base, la seule à pouvoir effacer le journal. Quand un compte est supprimé, ses événements restent, mais sans son identifiant ni son adresse IP, et les actions qui le visaient ne le désignent plus (§7). Les événements de Keycloak sont gardés 1 an aussi, mais restent entiers après l'effacement d'un compte (§7).

**Santé** : trois points de santé, ouverts sans jeton. `/health/live` dit seulement que l'API tourne ; `/health/ready` dit aussi que la base répond, en 5 secondes au plus : l'hébergeur s'en sert pour surveiller l'API et la redémarrer si besoin. `/health/tasks` dit si les tâches de fond vont bien : un service de surveillance qui l'interroge alerte quand l'une échoue 3 passages de suite, ou ne termine plus aucun passage. Ils répondent juste « Healthy » ou « Unhealthy » (503), sans aucun détail technique (§10). Hors du développement, ils ne répondent qu'aux noms du site, comme toutes les routes (§6) : la sonde de l'hébergeur envoie l'un de ces noms. Avec le réglage `HealthPort` (8081 dans l'image), ils ne répondent que sur ce port, que le proxy inverse ne publie pas, et ce port ne sert rien d'autre : l'état de la base et des tâches ne se lit que depuis le réseau de l'hébergeur. L'image Docker se sonde elle-même par ce port (HEALTHCHECK).

**Plusieurs instances** : toutes les instances de l'API peuvent tourner ensemble sur la même base. Ce qu'elles partagent est en base : les limites (§6) et les autorisations bancaires commencées. Chaque tâche de fond prend un verrou de la base avant chacun de ses passages : une tâche ne fait jamais deux passages en même temps, même sur deux serveurs. Aucune clé n'est à partager entre elles : chacune vérifie les jetons avec les clés publiques que publie Keycloak.


## 12. En cas d'incident

1. **Contenir** : fermer toutes les sessions chez Keycloak, changer les secrets, désactiver la fonctionnalité touchée si nécessaire.
2. **Évaluer** : quelles données, combien d'utilisateurs, depuis quand. Les journaux du §11 servent à ça.
3. **Notifier** :
   - la CNIL dans les **72 heures** s'il s'agit d'une violation de données personnelles (article 33 du RGPD) ;
   - les utilisateurs concernés si le risque pour eux est élevé (article 34).
4. **Corriger et documenter** : la cause, le correctif, et un test qui empêche le problème de revenir.


## 13. Ce qu'on ne fait volontairement pas

Pour rester proportionné à la taille du projet :
- pas d'expiration périodique des mots de passe ;
- pas de questions secrètes ;
- pas de cryptographie maison : uniquement des bibliothèques reconnues ;
- pas de chiffrement de chaque champ de la base (§7) ;
- pas de CAPTCHA par défaut, seulement si du spam apparaît sur l'inscription ou le support ;
- pas de pare-feu applicatif payant ni de test d'intrusion externe dans la première version : une auto-évaluation avec la liste du §14 suffit ;
- pas d'épinglage de certificat dans l'application mobile.


## 14. Liste de contrôle avant la mise en production

Chaque point porte son état et sa preuve : le test ou le travail de l'intégration continue qui le démontre à chaque envoi. Un point « Fait » reste prouvé tant que l'intégration continue passe. Un point « Code prêt : à confirmer au déploiement » est prêt dans le code, mais dépend aussi du serveur : il se vérifie pendant la répétition de la mise en production. Un point « Au déploiement » ne dépend pas du code : il se règle avec l'hébergement ou un prestataire.

| Point                                                                                                                                                | État                                   | Preuve                                                                                                                                                                                |
|------------------------------------------------------------------------------------------------------------------------------------------------------|----------------------------------------|---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| HTTPS et HSTS actifs, HTTP redirigé vers HTTPS                                                                                                       | Code prêt : à confirmer au déploiement | HSTS et redirection : `ApiInProductionModeTests` ; refus sans redirection : `HttpsOnlyTests`. Derrière le proxy, la redirection se fait au proxy, ou avec le réglage `https_port`     |
| En-têtes de sécurité vérifiés (par exemple avec Mozilla Observatory)                                                                                 | Code prêt : à confirmer au déploiement | `SecurityHeadersAssertions` dans les tests des routes, et `AnswersOfTheRealServerNeverNameItAndAreNeverStored` sur le vrai serveur ; reste Mozilla Observatory sur l'adresse publique |
| Mots de passe et codes de secours gardés par Keycloak, hachés ; aucun dans la base de l'API                                                          | Fait                                   | Migration 009 : `database/tests/test-migrations.sh` ; `KeycloakTokenJourneyTests`                                                                                                     |
| Limitation de débit active sur le lien du support, le support et les routes coûteuses ; blocage des comptes chez Keycloak                          | Fait                                   | Les tests « …IsLimitedTo… » de chaque route, `GlobalRateLimitTests`, `CostlyReadRateLimitTests`, `BankRateLimitTests`, `DatabaseAttemptCounterTests`                              |
| Proxy inverse déclaré dans le réglage `ReverseProxy` : sinon, toutes les limites par adresse IP compteraient l'adresse du proxy                      | Code prêt : à confirmer au déploiement | `ReverseProxyTests` ; l'adresse du proxy se déclare au déploiement                                                                                                                    |
| Envoi réel des e-mails branché : hors du développement, le serveur refuse de démarrer sans lui                                                       | Code prêt : à confirmer au déploiement | `SmtpEmailSenderTests`, `EmailSenderChoiceTests` ; restent le prestataire et un premier envoi réel                                                                                    |
| Liste de mots de passe divulgués installée dans le realm (`passwordBlacklist`)                                                                      | Code prêt : à confirmer au déploiement | `keycloak/tests/test-realm.py` (un mot de passe de la liste est refusé) ; le fichier doit être monté dans le Keycloak de la production                                               |
| Test d'accès croisé (utilisateur B vers les données de A) sur chaque route                                                                           | Fait                                   | `ForeignIdRequestTests`, et les tests « …OfAnotherUser… » de chaque route                                                                                                             |
| Aucune requête SQL construite par concaténation de texte                                                                                             | Fait                                   | Requêtes d'EF Core, et `SqlQuery` paramétrées ; CodeQL dans l'intégration continue                                                                                                    |
| Mode débogage désactivé, messages d'erreur génériques                                                                                                | Fait                                   | `ApiInProductionModeTests` : erreur générique, description OpenAPI non publiée ; l'image démarre en mode `Production`                                                                 |
| Aucun secret dans le code, `.env` ignoré par Git, détection de secrets passée                                                                        | Fait                                   | Travail « Recherche de secrets » (gitleaks) de l'intégration continue ; `.env` dans `.gitignore`                                                                                      |
| Clé d'API du prestataire bancaire sur le serveur seulement, absente de l'application mobile                                                          | Fait                                   | Clé privée lue dans un fichier des secrets (`BankProviderSettings`) ; l'application mobile n'existe pas encore                                                                        |
| Paramètre `state` vérifié au retour de la banque                                                                                                     | Fait                                   | `StateOfAnotherUserIsRefusedWithoutUsingTheCode`, `UnknownOrMissingStateIsRefused`, `StateServesOnlyOnce`, `StateExpiresAfterFifteenMinutes`                                          |
| Révocation chez le prestataire testée (déconnexion d'une banque, suppression d'un compte)                                                            | Code prêt : à confirmer au déploiement | Avec le faux prestataire : `DisconnectionRevokesThenDeletesTheBank`, `PassRevokesLateBanksThenErasesDueAccounts` ; reste une révocation réelle dans le bac à sable d'Enable Banking   |
| Contrat écrit avec Enable Banking, qui permet de lire les comptes d'autres personnes que le titulaire du compte développeur                          | Au déploiement                         | Ses conditions gratuites ne couvrent que l'usage personnel de ce titulaire ; le contrat confirme aussi son rôle de responsable distinct et le lieu de ses traitements                 |
| Aucune dépendance avec une faille critique connue                                                                                                    | Fait                                   | Étape « Refuser les paquets qui ont une faille connue » de l'intégration continue ; Dependabot                                                                                        |
| Base de données inaccessible depuis internet, utilisateur de base aux droits limités                                                                 | Code prêt : à confirmer au déploiement | Droits : sections 10, 19 et 23 des tests SQL ; l'isolement du réseau relève de l'hébergement                                                                                          |
| Sauvegardes chiffrées et restauration testée                                                                                                         | Code prêt : à confirmer au déploiement | Travail « Sauvegarde et restauration » de l'intégration continue ; restent la sauvegarde quotidienne planifiée, son stockage hors du serveur et la première restauration réelle       |
| SPF, DKIM et DMARC configurés                                                                                                                        | Au déploiement                         | Enregistrements DNS du domaine d'envoi                                                                                                                                                |
| Journalisation des événements de sécurité active                                                                                                     | Fait                                   | Les 15 types d'événement sont écrits par les cas d'utilisation et vérifiés par leurs tests ; `ForeignAccessJournalServiceTests`, `SecurityJournalCleanupBackgroundServiceTests`       |
| Aucun moyen de devenir administrateur depuis l'application                                                                                           | Fait                                   | Sections 10 et 19 des tests SQL : l'application ne peut ni écrire le rôle, ni lancer `fn_changer_role`                                                                                |
| Realm Keycloak : client de l'API aux trois seuls rôles utiles, autres appareils toujours déconnectés après un changement de mot de passe, `admin-cli` désactivé, identité redemandée avant chaque changement sensible            | Code prêt : à confirmer au déploiement | `keycloak/tests/test-realm.py`, lancé par la CI à chaque envoi, contre le Keycloak de `compose.yaml` ; à relancer contre le realm de production                                       |
| Comptes et données de test absents de la production                                                                                                  | Au déploiement                         | La base de production se crée neuve avec le script du MPD, qui n'ajoute que les types d'alerte                                                                                        |

Bilan : 11 points faits, 8 à confirmer au déploiement, 3 à faire au déploiement.
