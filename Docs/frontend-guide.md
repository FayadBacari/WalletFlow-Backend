# Guide du frontend

Ce guide dit ce que l'application et les pages web de WalletFlow doivent savoir pour appeler l'API. Le détail de chaque route (ses champs, sa réponse réussie et tous ses refus) est dans la description OpenAPI (§9).

« SS » désigne la stratégie de sécurité (`security-strategy.md`).


## 1. HTTPS et jetons

**L'API ne répond qu'en HTTPS, n'a aucun cookie ni session, et aucune règle CORS (SS §6).** Chaque requête d'un utilisateur porte son jeton de Keycloak dans l'en-tête `Authorization` (§2). Les pages web que l'API désigne (§3) sont servies par la même origine que l'API, sous `/api`.

**En développement :**
- Lance l'API avec son profil `https` : elle répond sur `https://localhost:7078`. Fais approuver son certificat de développement par ta machine, une seule fois : `dotnet dev-certs https --trust`.
- Le Keycloak de `compose.yaml` répond sur `http://localhost:8180`, realm `walletflow`.
- Le réglage `PublicWebsiteAddress` donne l'adresse des pages web dans les e-mails. En développement, il vaut `https://localhost:7078`, l'adresse de l'API. Remplace-le par celle du serveur des pages, avec `dotnet user-secrets`, pour que les liens des e-mails les ouvrent (§3).

**En production**, un proxy HTTPS sert les pages et relaie `/api` vers l'API (étape 17 du déploiement).


## 2. Connexion par Keycloak

Keycloak inscrit, connecte, confirme les adresses, récupère les mots de passe, débloque et garde la double authentification (SS §2 et §3). L'API n'a aucune route pour cela.

- **Connexion** : l'application ouvre la page de Keycloak dans le navigateur du système, avec PKCE (S256), et reçoit un jeton d'accès de 5 minutes et un jeton de rafraîchissement. Elle garde le jeton d'accès en mémoire, et le jeton de rafraîchissement dans le Trousseau (iOS) ou le Keystore (Android).
- **Chaque requête** porte l'en-tête `Authorization: Bearer <jeton d'accès>`, et l'en-tête `X-Installation-Id: <identifiant d'installation>` (voir « Installation »).
- **Première connexion** : toute route répond 403 avec la clé `profileRequired` dans `errors` tant que l'espace WalletFlow n'est pas créé. L'application montre alors les conditions générales d'utilisation et la case « J'ai au moins 18 ans », puis appelle `POST /api/account/profile` avec `{ acceptsTerms, confirmsAdult }`. La réponse 200 est celle de `GET /api/account/profile`. Un second appel rend le même profil. L'adresse vient du jeton : 403 si Keycloak ne l'a pas confirmée, 409 si les règles de l'API la refusent, et 400 avec `acceptsTerms` ou `confirmsAdult` si une case manque. L'API garde la version des conditions acceptées et sa date (CGU §1). Un 401 dit que le compte n'existe plus chez Keycloak (il vient d'être effacé) : l'application revient à l'écran de connexion. Juste après, elle enregistre son installation.
- **Installation** : à sa première ouverture, l'application tire au hasard un UUID, l'identifiant de son installation, et le garde dans le Trousseau (iOS) ou le Keystore (Android). Elle ne le change ni à la déconnexion ni à la connexion d'un autre compte. Elle appelle `PUT /api/devices/{installationId}` après chaque connexion à Keycloak et à chaque ouverture (204), et l'envoie dans l'en-tête `X-Installation-Id` de chaque requête. Toute autre route que la création du profil et cet enregistrement répond 403 avec la clé `installationRequired` si l'installation n'est pas enregistrée pour ce compte : l'application l'enregistre, puis refait la demande. La toute première installation d'un compte n'envoie pas d'alerte ; chaque nouvelle installation ensuite envoie l'e-mail « Nouvelle connexion » (GR Notifications). Un compte garde 20 installations : une installation inutilisée depuis longtemps peut être oubliée, et doit alors se réenregistrer. L'enregistrement est limité à 30 par heure ; un identifiant qui n'est pas un UUID non nul reçoit 400.
- **Adresse e-mail** : elle se change chez Keycloak (`kc_action=UPDATE_EMAIL`), qui redemande d'abord l'identité, puis fait confirmer la nouvelle adresse par un lien valable 24 heures. Jusqu'au clic, l'ancienne reste celle du compte ; une adresse déjà utilisée est refusée par Keycloak. À la requête suivante, l'API recopie la nouvelle adresse du jeton : `GET /api/account/profile` la montre, et l'ancienne adresse reçoit un e-mail qui prévient du changement (GR Compte).
- **Jeton expiré ou refusé** : 401. L'application rafraîchit le jeton d'accès, puis réessaie une fois ; si le refus revient, elle renvoie vers la connexion de Keycloak. Keycloak ferme la session après 30 minutes sans activité, 12 heures après la connexion, ou quand l'utilisateur change ou récupère son mot de passe sur un autre appareil.
- **Déconnexion** : l'application ferme la session chez Keycloak, et oublie ses jetons. L'API n'a pas de route de déconnexion.
- **Compte en suppression** : un jeton né d'une connexion d'avant la demande de suppression reçoit 401 avec la clé `reauthenticationRequired`. L'application relance la connexion de Keycloak en demandant de retaper le mot de passe (`prompt=login`). Le nouveau jeton annule la suppression, et un e-mail le confirme (GR Suppression). Passé les 30 jours, la suppression ne s'annule plus : toute route répond 401 avec la clé `accountBeingErased`. L'application affiche son message, revient à l'écran de connexion et ne relance pas Keycloak : se reconnecter n'y changerait rien.
- **Export et suppression** : `POST /api/account/export` et `POST /api/account/delete` s'appellent avec le jeton, sans corps : c'est Keycloak qui confirme l'identité. Le jeton doit venir d'une connexion de moins de 5 minutes ; sinon, la réponse est 401 avec la clé `reauthenticationRequired`. L'application relance alors la connexion de Keycloak avec `prompt=login` : le mot de passe, et le code si la double authentification est activée, ou une passkey (GR Compte, GR Suppression). Puis elle refait la demande avec le nouveau jeton. Rafraîchir le jeton ne suffit pas : il garde l'heure de la connexion d'origine. Après la demande de suppression, Keycloak ferme toutes les sessions du compte : l'application revient à l'écran de connexion.
- **Keycloak injoignable** : une route qui a besoin de lui (création du profil, export, suppression, désactivation de la double authentification, passkeys, lien du support, administration) répond 503. L'application affiche `title` et propose de réessayer plus tard. `GET /api/account/profile` répond quand même, avec `isTwoFactorEnabled` à `null` : l'application dit alors qu'elle ne connaît pas l'état de la double authentification.
- **Mot de passe, ajout d'une passkey, activation de la double authentification** : ils se gèrent chez Keycloak, par une page de Keycloak ouverte avec `kc_action` (par exemple `kc_action=UPDATE_PASSWORD`, `kc_action=webauthn-register-passwordless`, ou `kc_action=CONFIGURE_TOTP`, qui donne aussi les 12 codes de secours). Keycloak ne retire rien lui-même : `kc_action=delete_credential` est coupé.
- **Passkeys** : `GET /api/account/passkeys` donne les passkeys du compte, de la plus ancienne à la plus récente : `[{ id, label, createdAt }]`, où `label` peut être `null`. `DELETE /api/account/passkeys/{id}`, avec le jeton, sans corps, retire celle-ci. Comme pour l'export, le jeton doit venir d'une connexion de moins de 5 minutes, sinon 401 avec la clé `reauthenticationRequired`. La réponse 200 donne le message à afficher ; 404 si le compte n'a pas, ou plus, cette passkey. Le journal note chaque retrait (GR Auth).
- **Administration** : ses routes demandent un administrateur qui a activé la double authentification (403 sinon), avec un jeton né d'une connexion plus récente que cette activation. Un jeton plus ancien reçoit 401 avec la clé `reauthenticationRequired` : l'application relance la connexion de Keycloak avec `prompt=login`, qui demande alors le code, puis refait la demande.
- **Désactivation de la double authentification** : `DELETE /api/account/two-factor`, avec le jeton, sans corps. Comme pour l'export, le jeton doit venir d'une connexion de moins de 5 minutes, sinon 401 avec la clé `reauthenticationRequired` : l'application relance la connexion de Keycloak avec `prompt=login`, puis refait la demande. La réponse 200 donne le message à afficher : l'application d'authentification et les codes de secours sont retirés, et un e-mail prévient l'utilisateur (GR Auth, GR Notifications). 409 si la double authentification n'était pas activée. `isTwoFactorEnabled` de `GET /api/account/profile` se lit chez Keycloak.


## 3. Les pages web que l'API désigne

Les e-mails et la banque renvoient l'utilisateur vers trois pages web, à l'adresse de `PublicWebsiteAddress`. Seules les deux premières et la demande de support d'un visiteur appellent l'API sans jeton : `/bank-callback` passe la main à l'application.

| Page                  | Ouverte depuis                                                                                | Elle reçoit       | Elle appelle                                                                       |
|-----------------------|-----------------------------------------------------------------------------------------------|-------------------|------------------------------------------------------------------------------------|
| `/disable-two-factor` | L'e-mail envoyé par le support                                                                | `#token=…`        | `POST /api/account/disable-two-factor` avec `{ token, password }`                  |
| `/support`            | Le lien de support des alertes de sécurité, des réponses du support et des avis sur le compte | Rien              | `POST /api/support-requests/visitor`, ou `/api/support-requests` avec un jeton     |
| `/bank-callback`      | La banque, à la fin de l'autorisation                                                         | `?code=…&state=…` | Rien : elle ouvre l'application, qui appelle l'API avec son jeton                  |

**Le jeton d'un lien est après le `#`** : le navigateur ne l'envoie jamais à un serveur, et il n'apparaît dans aucun journal. La page le lit dans `location.hash`, puis l'envoie dans le corps de la requête. Le mot de passe demandé par `/disable-two-factor` est celui de Keycloak, qui le vérifie.

**La connexion d'une banque :**
1. `GET /api/banks` donne la liste des banques.
2. `POST /api/bank-connections` avec `{ bankName }` donne `{ bankAddress }` : envoie le navigateur à cette adresse.
3. La banque le renvoie vers `/bank-callback`. Cette adresse doit ouvrir l'application : lien universel sur iOS, App Link sur Android. L'application envoie alors `POST /api/bank-connections/finish` avec son jeton et `{ code, state }`, les deux valeurs reçues, telles quelles, même s'il en manque une : l'API répond le refus à afficher. Le jeton est exigé : le `state` est lié au compte qui a lancé la connexion, et le jeton prouve que c'est ce compte qui la termine (SS §7). Sans lui, une adresse de banque envoyée à quelqu'un d'autre rattacherait sa banque au compte de l'expéditeur. Si l'application n'est pas installée, la page dit de l'ouvrir. Ce lien vers l'application n'est pas encore en place : il arrive avec le nouveau prestataire bancaire. D'ici là, une connexion lancée depuis l'application ne peut pas aboutir.
4. Le renouvellement suit le même chemin : `POST /api/bank-connections/{connectionId}/renew` donne `{ bankAddress }`.


## 4. Les formats

- Les corps des requêtes sont en JSON, avec l'en-tête `Content-Type: application/json`. Tout autre format est refusé (415).
- Les champs s'écrivent en camelCase : `amountInCents`, `contactEmail`.
- **Un montant est un nombre entier de centimes**, écrit comme un nombre JSON. L'API refuse `"3000"` écrit comme un texte (SS §5).
- Une date s'écrit `AAAA-MM-JJ`. Une date avec une heure est en UTC, au format ISO 8601 : convertis-la à l'heure de l'utilisateur pour l'afficher.
- Les valeurs des listes s'écrivent en texte, en camelCase : `inProgress`, `inError`, `beingDeleted`.
- Les opérations arrivent par pages de 50, numérotées de 1 à 200. Les opérations plus anciennes se retrouvent en filtrant
  par dates. `totalCount` s'arrête à 10 001 : à cette valeur, affiche « plus de 10 000 ».
- Les valeurs passées dans l'adresse s'écrivent comme les champs du JSON, et OpenAPI les nomme ainsi : `?from=2026-11-01&to=2026-11-30&accountId=…`. Une valeur refusée revient sous ce même nom dans `errors`.


## 5. Les erreurs

Toute erreur d'une route `/api` suit le format « problem details » (`application/problem+json`) :
- `title` : le message à afficher, en français ;
- `status` : le code de la réponse ;
- `type` : un lien vers la définition du code ;
- `errors` : pour un 400, les messages de chaque champ refusé ; pour un 401 ou un 403, la clé qui dit quoi faire (§2).

Pour un 400, chaque clé de `errors` est le nom JSON du champ refusé : affiche ses messages sous ce champ. La clé `general` ne vise aucun champ : la requête est illisible.

| Code | Sens                                                                                                  | Ce que fait l'application                                               |
|------|-------------------------------------------------------------------------------------------------------|-------------------------------------------------------------------------|
| 400  | La requête est refusée                                                                                | Affiche les messages de `errors`                                        |
| 401  | Le jeton manque, a expiré ou est refusé ; ou il faut se reconnecter (`reauthenticationRequired`)      | Rafraîchit le jeton, ou relance la connexion de Keycloak (§2)           |
| 403  | Une action réservée à l'administration ; un compte sans profil, ou sans installation enregistrée (§2) | Crée le profil, enregistre l'installation, ou affiche `title`           |
| 404  | La ressource n'existe pas, ou elle appartient à un autre compte                                       | Affiche `title`, puis recharge la liste                                 |
| 409  | La demande n'est pas possible dans l'état actuel, ou les données ont changé entre-temps               | Affiche `title`, puis recharge les données                              |
| 413  | La requête est trop volumineuse                                                                       | Affiche `title`                                                         |
| 415  | Le corps n'est pas du JSON                                                                            | C'est une erreur de l'application                                       |
| 429  | Trop de demandes                                                                                      | Attends le nombre de secondes de l'en-tête `Retry-After`, puis réessaie |
| 500  | Une erreur inattendue                                                                                 | Affiche `title`                                                         |
| 503  | La banque ou Keycloak ne répond pas                                                                   | Affiche `title`, puis réessaie plus tard                                |

La description OpenAPI dit, route par route, lesquels de ces codes elle peut donner.


## 6. Les limites de débit

Au-delà d'une limite, l'API répond 429 avec l'en-tête `Retry-After`.

| Limite                   | Valeur                                     | Routes                                                                                                                 |
|--------------------------|--------------------------------------------|------------------------------------------------------------------------------------------------------------------------|
| Toutes les requêtes      | 600 par minute et par adresse IP           | Toutes                                                                                                                 |
| Lectures coûteuses       | 60 par minute et par utilisateur, ensemble | `GET /api/transactions`, `/api/charts/*`, `/api/suggestions`                                                           |
| Banque                   | 20 par heure et par utilisateur, ensemble  | `GET /api/banks`, `POST /api/bank-connections`, `…/renew`, `…/finish`, `DELETE /api/bank-connections/{connectionId}`   |
| Mise à jour des soldes   | 1 par minute et par utilisateur            | `POST /api/bank-connections/refresh`                                                                                   |
| Moyens de connexion      | 10 par heure et par adresse IP, ensemble   | `DELETE /api/account/two-factor`, `DELETE /api/account/passkeys/{id}`                                                  |

Chaque limite compte dans une fenêtre glissante : `Retry-After` donne le moment exact où un essai se libère. Une limite par utilisateur suit le compte, même connecté sur plusieurs appareils.

**À chaque ouverture de l'application**, appelle `POST /api/bank-connections/refresh` pour mettre les soldes à jour (`gestion-rules.md`, Comptes Bancaires). Évite d'appeler deux fois la même lecture coûteuse, par exemple quand une page s'affiche deux fois.

Les autres limites, propres à une action (export, suppression, lien du support…), sont dans SS §6. Celles de la connexion sont chez Keycloak.


## 7. Ce que les règles de gestion confient à l'application

- La page d'accueil, ouverte aux visiteurs.
- Le type des graphiques : anneau ou camembert pour la répartition des dépenses, barres ou courbe pour l'évolution mois par mois.
- La date et l'heure de la dernière mise à jour des soldes.
- Une confirmation avant de déconnecter une banque, et avant de demander la suppression du compte.
- Pour un dépassement de catégorie, le choix de fixer ou non le budget proposé en acceptant la stratégie : `POST /api/suggestions/{suggestionId}/accept` avec `{ setBudget }`. Le budget proposé est `proposedBudgetInCents` dans la liste, et la réponse donne le nouveau budget (`newBudgetInCents`), ou `null` si rien n'a changé.


## 8. Les versions de l'API

Les routes n'ont pas de préfixe de version : les routes actuelles sont la version 1. Elles ne changeront pas d'une façon qui casse l'application. Si un changement incompatible devient nécessaire, il passera par de nouvelles routes `/api/v2/…`, à côté des anciennes, qui resteront en place.


## 9. La description OpenAPI

- Elle n'est publiée qu'en développement : `https://localhost:7078/openapi/v1.json`.
- Elle décrit chaque route : ses champs, sa réponse réussie avec son type, et chacun de ses refus avec sa description en français.
- Chaque test de l'API vérifie que ses réponses y sont décrites : un refus ajouté sans être décrit fait échouer les tests.
- Elle peut servir à générer un client typé pour l'application.
