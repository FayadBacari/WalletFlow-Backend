# Audit du backend WalletFlow

> 12/12/2026. Ce rapport couvre tout le backend : le code, les scripts de base, la configuration, les tests, la CI, le realm Keycloak et les documents. Chaque défaut grave a été rejoué pour le confirmer. Aucun fichier du projet n'a été modifié ; ce rapport est le seul ajout.
>
> 13/12/2026 : tous les constats ont été traités ; la [section 9](#9-corrections-du-13122026) dit comment, avec les preuves et ce qui reste. La CI a tourné pour la première fois le même jour ; elle est au vert depuis le 14/12/2026 (9.10).

## 1. Périmètre et méthode

### Ce qui a été lu

Tout a été lu, fichier par fichier :

- 159 fichiers C# : 118 dans `src` et 41 dans `tests`, soit 14 258 lignes réparties dans 31 projets ;
- les scripts SQL :
  - `Docs/merise/mpd.sql` et `mpd-tests.sql` ;
  - `database/migrations/002` et `003` ;
  - `database/perf` et `database/dev` ;
- les 14 documents de `Docs` ;
- le realm Keycloak et son script de démarrage ;
- la CI et Dependabot ;
- les fichiers de construction et de style : `Directory.*.props`, `global.json`, `.editorconfig`, `.gitignore` ;
- la configuration : `appsettings*.json` et `launchSettings.json`.

### État de départ

| Contrôle | Résultat |
|---|---|
| Compilation Release | 0 avertissement, 0 erreur |
| Format du code | Vérifié |
| Tests | 329 réussis sur 329 |

### Essais

- **Fichier de tests temporaire** : `tests/WalletFlow.IntegrationTests/AuditTemporaire/EssaisAuditTests.cs`.
  - Il a tourné seul, sur une base jetable.
  - Il a ensuite été supprimé, puis le projet a été recompilé.
  - Aucune base `walletflow_it_*` ne reste.
- **Keycloak** : l'essai a tourné sur une copie jetable de Keycloak 26.8.2, avec une base en mémoire et les ports 8281 et 9281. La copie a été arrêtée puis effacée.
- **Actions GitHub** : leurs empreintes ont été comparées aux étiquettes publiques avec `git ls-remote`.

### Gravités

| Gravité | Sens |
|---|---|
| **C** critique | Une règle obligatoire ne marche pas, ou des données sont en danger |
| **M** majeur | Un défaut réel, qui touche l'utilisateur ou l'exploitation |
| **m** mineur | Un défaut limité, un cas limite ou une incohérence |
| **i** info | Du style, une dette légère ou une amélioration possible |

Chaque constat porte l'une de deux mentions :

- **confirmé par l'essai** ;
- **constaté à la lecture**.

### Chemins abrégés

| Abrégé | Chemin complet |
|---|---|
| `Users.Application/…` (même forme pour chaque module et chaque couche) | `src/Modules/Users/WalletFlow.Users.Application/…` |
| `BuildingBlocks.Infrastructure/…` | `src/BuildingBlocks/WalletFlow.BuildingBlocks.Infrastructure/…` |
| `BuildingBlocks/…` | `src/BuildingBlocks/WalletFlow.BuildingBlocks/…` |
| `Api/…` | `src/Host/WalletFlow.Api/…` |
| `Database/…` | `src/Host/WalletFlow.Database/…` |
| `ServiceDefaults/…` | `src/Aspire/WalletFlow.ServiceDefaults/…` |
| `IntegrationTests/…` | `tests/WalletFlow.IntegrationTests/…` |

Les autres chemins partent de la racine du dépôt.

## 2. Notes

| Critère | Note |
|---|---|
| Qualité du code | **14/20** |
| Cohérence du code entre les pages | **15/20** |
| Qualité de l'architecture logicielle | **15/20** |
| Stratégie de sécurité | **14/20** |
| Cohérence de l'architecture pour ce genre de projet | **16/20** |
| **Moyenne** | **14,8/20** |

### Qualité du code : 14/20

**Pour**

- Le code est très soigné et lisible : noms précis, commentaires en français, classes courtes, objets valeur, enregistrements immuables.
- Les bonnes pratiques sont tenues partout :
  - `TimeProvider` pour l'heure ;
  - jetons d'annulation transmis ;
  - journaux générés à la compilation (`LoggerMessage`) ;
  - aucun appel bloquant.
- Tous les analyseurs tournent au niveau le plus strict (CA, Sonar, Meziantou). Les avertissements comptent comme des erreurs, et le build n'en a aucun.

**Contre**

Les essais ont confirmé des défauts dans des parcours importants :

- la suppression pour inactivité n'aboutit jamais (C1) ;
- le détecteur d'abonnements en invente chez tout marchand fréquent (M1) ;
- des entrées limites donnent des réponses 500 (m1, m27) ;
- certains codes d'erreur ne sont pas stables (m16, m17) ;
- un champ absent change un réglage sans erreur (m18).

### Cohérence du code entre les pages : 15/20

**Pour**

Les cinq modules suivent le même moule :

- les mêmes couches : Domain, Application, Infrastructure et Contracts ;
- les mêmes pièces : unité de travail, dépôts, gestionnaires et points d'entrée ;
- des conventions de nommage et de commentaire tenues partout.

**Contre**

Une douzaine de divergences entre fichiers voisins :

- la validation des requêtes :
  - Subscriptions utilise des types nullables avec `NotNull` ;
  - les autres modules utilisent des types valeur (m18) ;
  - deux validateurs ne posent `WithErrorCode` que sur la dernière règle de la chaîne (m16) ;
- les tris : selon la culture du serveur ici, en ordinal là (i23, i31) ;
- deux curseurs de pagination, aux formats différents (i35) ;
- trois façons de retirer les accents (i34) ;
- le fuseau de Paris chargé deux fois (i12) ;
- le libellé coupé deux fois (i30) ;
- un gestionnaire qui crée sa propre portée (i45) ;
- un journal de sécurité tantôt avec, tantôt sans identifiant d'utilisateur (m12) ;
- la règle « un cas par fichier » de l'ADR 0001, ni suivie ni déclarée (D2).

### Qualité de l'architecture logicielle : 15/20

**Pour**

- Un monolithe modulaire dont les frontières sont vérifiées par des tests d'architecture (ArchUnitNET).
- Des couches hexagonales et des contrats entre modules.
- Une messagerie durable (outbox et inbox Wolverine) et des gestionnaires idempotents.
- La RLS en plus des filtres EF, et un schéma par module.
- Un schéma SQL versionné, couvert par 70 tests.
- Une couche anti-corruption devant Salt Edge.

**Contre**

- Des transactions restent ouvertes pendant les appels HTTP à Salt Edge (M3). Elles occupent des connexions d'un pool que l'API partage avec les files.
- Les politiques RLS d'écriture exigent le `sub`, et les traitements de fond ne l'ont pas : c'est la cause de C1.
- Les paiements de tous les utilisateurs passent par une seule file séquentielle (m29).
- Le planificateur réclame une tâche sans bail : une exécution peut se perdre (m19).
- Le contrôle « prêt » ignore la version du schéma (m14).
- Le code des gestionnaires est généré au démarrage, en production (m8).
- La file d'erreur n'a pas de durée de conservation (M4).

### Stratégie de sécurité : 14/20

**Pour**

Le cœur est solide :

- **isolation des données** : RLS, filtres EF et clés étrangères composites, avec un test qui appelle chaque route `{id}` au nom d'un autre utilisateur ;
- **jetons** : RS256 validé strictement, éprouvé par une batterie de jetons hostiles ;
- **callbacks** : signés, récents et de taille bornée ; leur contenu sert seulement de signal, puis l'état est relu auprès de Salt Edge ;
- **protections générales** : limites de débit, en-têtes de sécurité, rôles de base au moindre privilège ;
- **Keycloak** : PKCE, ni flux implicite ni ROPC, rotation des jetons de rafraîchissement, protection contre la force brute ;
- **document** : un vrai modèle de menace.

**Contre**

- Un secret public, lisible dans le dépôt, peut devenir celui du client d'administration de Keycloak (M2, confirmé).
- La conformité RGPD est en défaut :
  - C1 : les comptes inactifs ne sont jamais supprimés ;
  - M4 : des données de paiement restent sans limite dans la file d'erreur.
- La traçabilité est faible :
  - journal de sécurité incomplet (m12, m13) ;
  - événements Keycloak non activés (m39).
- Le masquage automatique des journaux est promis mais absent (D4).
- Les secrets ne sont pas exigés au démarrage (m20, m25).

### Cohérence de l'architecture pour ce genre de projet : 16/20

**Pour**

Les choix collent au besoin, une application de suivi des dépenses pour des particuliers en France :

- un monolithe modulaire, adapté à une petite équipe ;
- PostgreSQL avec RLS, pour des données financières personnelles ;
- une messagerie durable, pour des synchronisations bancaires qui échouent souvent ;
- une couche anti-corruption devant un agrégateur DSP2.

**Contre**

- Keycloak est lourd à exploiter pour une petite équipe : ses mises à jour, sa base, son SMTP, son realm.
- La RLS ajoute une complexité qui a déjà produit C1.
- La file séquentielle unique ne suivra pas la croissance du nombre d'utilisateurs.

## 3. Bilan chiffré

| Gravité | Code et configuration | Documents | Total |
|---|---|---|---|
| C | 1 | 0 | **1** |
| M | 4 | 0 | **4** |
| m | 39 | 5 | **44** |
| i | 62 | 5 | **67** |
| **Total** | 106 | 10 | **116** |

## 4. Essais

| Essai | Scénario | Résultat | Constat |
|---|---|---|---|
| E1 | `SupprimerCompte` lancé comme le fait la tâche d'inactivité, puis `SuppressionCompteDemandee` publié sur la file | `DbUpdateConcurrencyException` (0 ligne modifiée). Profil, données et compte Keycloak intacts. Message replanifié | C1 |
| E2a | C passe sous D (déplacement ralenti de 2 s) ; pendant ce temps, E est créée sous C | 200 puis 201 : une catégorie se retrouve au 3e niveau | m1 |
| E2b | X passe sous Y pendant que Y passe sous X | Interblocage PostgreSQL 40P01, puis 500. Pas de cycle | m1, m15 |
| E3 | `repartition?mois=9999-12`, `repartition?debut=9999-01-01&fin=9999-12-31`, et `paiements` aux mêmes dates | 500, 500 et 200 | m27 |
| E4a | Un café à 3,50 € chaque jour pendant 120 jours, puis 3 de plus | 6 abonnements hebdomadaires. Ensuite, aucune alerte ni e-mail | M1 |
| E4b | Des courses tous les 3 ou 4 jours, de 18 à 95 €, soit 52 achats sur 180 jours | 12 abonnements : 2 mensuels, 8 trimestriels, 2 hebdomadaires | M1 |
| E5 | `version: ""`, `codeBanque: ""`, puis `codeBanque` de 101 caractères | Codes `NotEmptyValidator`, `LengthValidator`, `LengthValidator` | m16 |
| E6 | JSON coupé, champ du mauvais type, puis `{}` sur les préférences | 400 sans `code` dans les trois premiers cas. `{}` donne 204 et coupe les alertes par e-mail | m17, m18 |
| E7 | Realm importé sans la variable du secret, puis demande de jeton | Le secret enregistré est le texte `${…}`, et le jeton est délivré (HTTP 200) | M2 |
| E8 | Empreintes des 5 actions GitHub | Toutes conformes à leur étiquette | — |

## 5. Constats sur le code et la configuration

### 5.1 Critique

#### C1. La suppression pour inactivité n'aboutit jamais (RG-RGPD-04)

**Confirmé par l'essai (E1).**

**Où**

- `Users.Application/Cas/SuppressionCompte.cs:30`
- `BuildingBlocks.Infrastructure/Persistance/UniteDeTravail.cs:27-30`
- `Docs/merise/mpd.sql:461` : la politique `utilisateur_modification`

**Ce qui se passe**

1. La tâche quotidienne publie `SuppressionCompteDemandee` (`Users.Application/Cas/Inactivite.cs:34`).
2. Le gestionnaire exécute `SupprimerCompte` au nom de l'utilisateur. Seul son identifiant est posé ; son `sub` reste vide.
3. Le profil n'est pas encore marqué, donc `MarquerSuppression` lance un `UPDATE users.utilisateur`.
4. La politique RLS d'écriture exige `sub_keycloak = sub_courant()`. Aucune ligne n'est modifiée.
5. EF lève `DbUpdateConcurrencyException`.
6. Le message est repris : 5 s, 30 s, puis 5 min, 30 min, 2 h, 6 h et 12 h (`Users.Infrastructure/Messagerie/Gestionnaires.cs:17-25`).
7. Il finit dans la file d'erreur.
8. Le lendemain, la tâche le publie à nouveau, puisque le profil n'est toujours pas marqué.

Au bout du compte :

- chaque jour, une nouvelle entrée en file d'erreur par utilisateur inactif ;
- le compte, les données bancaires et le compte Keycloak sont gardés sans limite.

**Pourquoi les tests ne l'ont pas vu**

- La suppression demandée par l'utilisateur, elle, fonctionne : le marquage se fait pendant sa requête, qui porte son `sub`.
- Le seul test de l'inactivité est un test unitaire, avec des faux.
- Le « correctif » décrit dans `Docs/rapport-attaque.md:28-30` est justement la ligne qui échoue.

**Conséquences**

- L'obligation RGPD de durée de conservation n'est pas tenue, et rien ne le signale.
- La file d'erreur grossit chaque jour (voir M4).

**Piste**

- Marquer la suppression par le registre (rôle `walletflow_systeme`) avant de publier le message.
- Ou bien poser aussi le `sub` dans l'exécuteur.
- Dans les deux cas, ajouter un test d'intégration de bout en bout.

### 5.2 Majeurs

#### M1. Le détecteur invente des abonnements chez tout marchand fréquent

**Confirmé par l'essai (E4).**

**Où**

- `Subscriptions.Domain/Detecteur.cs:21` : boucle répétée sur un même groupe.
- `Subscriptions.Domain/Detecteur.cs:67-70` : choix de la suite la plus longue, en sautant les paiements intercalés.

**Ce qui se passe**

Dans un groupe de montants proches, le détecteur cherche une sous-suite à intervalle régulier, en sautant les paiements entre deux. Il recommence ensuite sur les paiements qui restent. Des achats quotidiens contiennent donc toujours des sous-suites « hebdomadaires » :

- un café par jour donne 6 abonnements hebdomadaires ;
- des courses tous les 3 ou 4 jours donnent 12 abonnements.

**Écart à la règle**

RG-ABO-03 dit : un groupe devient un abonnement quand « ses paiements se suivent à intervalle régulier ». Les paiements du café se suivent chaque jour, pas chaque semaine.

La règle ne dit rien d'un doublon qui arriverait avant la détection. Cela explique le choix du code, mais l'effet est massif.

**Conséquences**

- Chez la plupart des utilisateurs, la liste « à confirmer » est noyée sous les faux abonnements : café, boulangerie, supermarché, transports.
- Ces faux abonnements sont surveillés : `Subscriptions.Domain/Abonnement.cs:42` inclut les abonnements « à confirmer ». Des alertes sur de faux abonnements restent donc possibles, même si E4a n'en a produit aucune.

**Piste**

- Exiger que les paiements d'un groupe tiennent l'intervalle, avec peu d'intrus : par exemple, au plus un paiement intercalé par période.
- Cela demande de préciser RG-ABO-03 : c'est une décision à prendre de ton côté.

#### M2. Le secret du client d'administration Keycloak peut devenir un texte public

**Confirmé par l'essai (E7).**

**Où**

- `keycloak/walletflow-realm.json:108` : `"secret": "${KC_ADMIN_CLIENT_SECRET}"`, sans valeur par défaut.
- Ce client a le rôle `manage-users` (`:125`, `:148`).

**Ce qui se passe**

Si la variable manque au moment de l'import, Keycloak enregistre le texte `${KC_ADMIN_CLIENT_SECRET}` comme secret. L'essai a obtenu un jeton `client_credentials` avec ce texte.

Ce qui protège, et ce qui ne protège pas :

- le script local crée la variable avec `.outils/keycloak.env`, mais pas si ce fichier existe déjà sans elle ;
- rien ne protège un import en production, et `Docs/deploiement.md:12` ne prévient pas ;
- `--import-realm` ne réimporte jamais un realm existant : un mauvais secret reste en place.

**Conséquence**

Quiconque lit le dépôt peut obtenir un jeton qui crée, modifie ou supprime n'importe quel compte.

**Piste**

- Refuser l'import si la variable manque, dans le script comme dans la procédure de déploiement.
- Ou retirer le secret du realm et le générer dans Keycloak.
- Ajouter un contrôle en CI.

#### M3. Des transactions restent ouvertes pendant les appels HTTP à Salt Edge

**Constaté à la lecture.**

**Où**

- `Banking.Application/Cas/SynchroniserConnexion.cs:64` : le verrou `pg_try_advisory_xact_lock` ouvre la transaction, qui reste ouverte jusqu'à `:146`. Le commentaire de `:88` le dit.
- Pendant ce temps, l'import parcourt page par page les transactions de chaque compte (`:228`, `:252`).
- `Banking.Application/Cas/GestionConnexions.cs` lit d'abord la base, ce qui ouvre la transaction (`BuildingBlocks.Infrastructure/Persistance/UniteDeTravail.cs:26`), puis appelle Salt Edge. Cinq méthodes suivent ce schéma (lecture, puis appel) :
  - `:80`, puis `:94` ;
  - `:102`, puis `:114` ;
  - `:121`, puis `:137` ;
  - `:147`, puis `:154` ;
  - `:164`, puis `:171`.

**Ce qui se passe**

- Chaque appel peut durer jusqu'à 30 s (`ServiceDefaults/ExtensionsServiceDefaults.cs:51`).
- Un premier import de 24 mois enchaîne des dizaines d'appels.
- Pendant tout ce temps, une connexion du pool reste « idle in transaction ». Ce pool compte 40 connexions par défaut (`Api/Socle/Persistance.cs:26`) et l'API le partage avec Wolverine.

**Conséquences**

- Une lenteur de Salt Edge peut épuiser le pool, et donc figer l'API et les files.
- Les longues transactions freinent aussi le nettoyage de PostgreSQL (autovacuum).

**Piste**

- Lire la base, valider, appeler Salt Edge, puis écrire dans une nouvelle transaction.
- Pour la synchronisation, remplacer le verrou de transaction par un verrou de session, ou par une marque « synchro en cours » datée.

#### M4. Des données de paiement restent sans limite dans la file d'erreur

**Constaté à la lecture.**

**Où**

- `Api/Socle/Messagerie.cs:26-37` : aucune expiration n'est réglée pour la file d'erreur.
- `database/migrations/002_infrastructure_technique.sql:34` : la table `wolverine_dead_letters`.

**Ce qui se passe**

- Un message qui échoue pour de bon reste dans la file d'erreur pour toujours.
- `PaiementsRecus` porte des libellés, des montants et des marchands.
- La suppression du compte (security-strategy §11) ne touche pas cette table.

Cela arrive dans trois cas :

- une panne de base de plus de 2 h 30 environ, pour `PaiementsRecus` ;
- un défaut dans un gestionnaire ;
- C1, chaque jour.

**Conséquence**

Des données financières personnelles sont conservées sans limite, y compris après la suppression du compte.

**Piste**

- Activer l'expiration de la file d'erreur de Wolverine, par exemple à 30 jours.
- Inscrire cette durée dans la stratégie de sécurité, et surveiller la file.

### 5.3 Mineurs

#### Base de données et migrations

| N° | Où | Constat |
|---|---|---|
| m1 | `Docs/merise/mpd.sql:200-201` | Le déclencheur des catégories ne prend son verrou qu'à l'insertion. **Confirmé (E2a)** : une sous-catégorie créée sous C, pendant que C passe sous D, donne trois niveaux (contraire à RG-CAT-03). **Confirmé (E2b)** : deux déplacements croisés finissent en interblocage, puis en réponse 500. |
| m2 | `Docs/merise/mpd.sql:33` | `walletflow_systeme` est créé avec l'attribut `BYPASSRLS`. Sur beaucoup de PostgreSQL managés, seul un superutilisateur peut le donner, et `Docs/deploiement.md` ne le dit pas. À vérifier avant de choisir l'hébergeur. |
| m3 | `Docs/merise/mpd.sql:568` | `walletflow_systeme` lit toutes les colonnes de `users.utilisateur`, e-mail compris. Le registre n'utilise pourtant que des identifiants et des dates : le moindre privilège n'est pas respecté. |
| m4 | `database/migrations/002_infrastructure_technique.sql`, `Api/Socle/Messagerie.cs:29` | Le schéma de Wolverine 6.68.2 est figé (`AutoCreate.None`), et aucun test ne le compare à celui qu'attend Wolverine. Une montée de version peut casser en marche (voir m36). |
| m5 | `Database/Migrateur.cs:56`, `:95` | La vérification (`LireManquantsAsync`) crée le schéma `migration` : une lecture a un effet de bord. Elle ne contrôle pas non plus l'empreinte des scripts déjà appliqués : un script modifié après coup passe pour « à jour ». |

#### Hôte et socle commun

| N° | Où | Constat |
|---|---|---|
| m6 | `Api/Program.cs:46` | `UseHttpsRedirection` s'applique aussi à `/sante/*`. Avec `HTTPS_PORT` réglé (`Docs/deploiement.md:54`), une sonde HTTP envoyée directement au conteneur reçoit 307 au lieu de 200 ou 503. |
| m7 | `Api/appsettings.json:17`, `:26` | `Keycloak:Autorite` et `Emails:Expediteur` ont des valeurs factices (domaine `.invalid`) qui passent la validation. Un oubli en production passe inaperçu au démarrage. |
| m8 | `Api/WalletFlow.Api.csproj:26` | Avec `WolverineFx.RuntimeCompilation`, Wolverine génère et compile son code au démarrage, en production : plus de mémoire et un démarrage plus lent. En production, la voie conseillée est le code pré-généré. |
| m9 | `Api/Socle/Securite.cs:110-113` | Seules des adresses de proxy exactes sont acceptées, pas des réseaux entiers. Sans `Proxy:Adresses`, tout le trafic anonyme partage le compteur de l'adresse du proxy, callbacks Salt Edge compris. Un tiers peut épuiser ce compteur et faire refuser les callbacks. |
| m10 | `Api/Socle/Securite.cs:86` | La limite Anonyme (300 par minute et par adresse) s'applique aussi aux callbacks de Salt Edge, qui viennent de quelques adresses seulement. Avec beaucoup d'utilisateurs, des callbacks recevront 429 et arriveront en retard ; la vérification quotidienne rattrape. |
| m11 | `Api/Socle/Securite.cs:83`, `Banking.Infrastructure/Http/PointsEntreeBanking.cs:22-24`, `Users.Infrastructure/Http/PointsEntreeUsers.cs:28`, `:31` | La politique Couteuse est un seul compteur (10 par heure), partagé par l'ouverture, l'actualisation et le renouvellement d'une connexion, l'export et la suppression du compte. Dix actualisations bloquent l'export et la suppression pendant une heure : un droit RGPD est retardé. |
| m12 | `Api/Socle/Securite.cs:92`, `Api/Socle/GestionErreurs.cs:28`, `:32` | Le journal de sécurité écrit `null` à la place de l'identifiant de l'utilisateur, alors que §9 de la stratégie le demande. Il écrit aussi une ligne par réponse 429 : un client qui insiste remplit les journaux. |
| m13 | `Users.Infrastructure/Http/PointsEntreeUsers.cs:58`, `Banking.Infrastructure/Http/CallbacksSaltEdge.cs:67-73`, `Users.Application/Cas/Inactivite.cs:34` | Trois cas manquent au journal de sécurité. **Le refus 403** `authentification-trop-ancienne`. **Le callback d'un client inconnu**, que §6 dit pourtant « ignoré et journalisé ». **La suppression pour inactivité**, alors que l'événement prévoit un paramètre `origine`. |
| m14 | `Api/Socle/ControleBase.cs:14-16` | `/sante/pret` exécute `SELECT 1` sans vérifier la version du schéma. Une API déployée avant la migration se dit prête, puis échoue. |
| m15 | `BuildingBlocks.Infrastructure/Persistance/ErreursBase.cs:31` | Les erreurs SQL sont reconnues au texte français des messages des déclencheurs : un message reformulé casse la traduction sans bruit. Les interblocages (40P01) et les conflits de sérialisation ne sont pas traduits : E2b donne une réponse 500. |
| m16 | `BuildingBlocks.Infrastructure/Http/Validation.cs:34`, `Users.Application/Cas/Profil.cs:26`, `Banking.Application/Cas/GestionConnexions.cs:38-39` | Le code renvoyé est celui de la première erreur, mais `WithErrorCode` ne s'applique qu'à la dernière règle d'une chaîne. **Confirmé (E5)** : on reçoit `NotEmptyValidator` et `LengthValidator`, avec des messages générés (« 'Code Banque' doit contenir… »). |
| m17 | `Api/Socle/ContratOpenApi.cs:67` | **Confirmé (E6)** : un JSON illisible ou un champ du mauvais type reçoit 400 « Bad Request » sans `code`. La liaison du corps le refuse avant le filtre, alors que le contrat promet un code stable. |
| m18 | `Users.Application/Cas/Profil.cs:30`, `Ledger.Application/Cas/GestionPaiements.cs:42` | Un champ de type valeur absent prend sa valeur par défaut, sans erreur. **Confirmé (E6)** : `PUT /v1/me/preferences {}` coupe les alertes par e-mail. `{}` sur le choix de catégorie donne `Guid.Empty`, donc 404 au lieu de 400. Subscriptions fait juste (types nullables avec `NotNull`) : les modules divergent. |
| m19 | `BuildingBlocks.Infrastructure/Planification/PlanificateurTaches.cs:92-106` | Le planificateur réclame l'échéance, puis exécute la tâche, sans bail. Un arrêt entre les deux perd l'exécution du jour (inactivité, purge, vérifications) jusqu'au lendemain. |

#### Users

| N° | Où | Constat |
|---|---|---|
| m20 | `Users.Infrastructure/Keycloak/OptionsKeycloak.cs:26`, `AdministrationKeycloak.cs:37` | `ClientAdministration` et `SecretAdministration` ne sont pas exigés au démarrage, contrairement à ce que promet §8 de la stratégie. Leur absence se découvre à la première suppression de compte. |

#### Banking

| N° | Où | Constat |
|---|---|---|
| m21 | `Docs/merise/mpd.sql:338-341`, `Banking.Application/Cas/SynchroniserConnexion.cs:178` | Une 6e connexion peut naître d'une course : deux écrans ouverts alors que l'utilisateur a déjà 4 connexions. Le déclencheur refuse alors l'insertion au second callback, et le message part en file d'erreur après ses reprises. Chez Salt Edge, la connexion reste active : le consentement vit, il est facturé, et il n'est jamais révoqué. |
| m22 | `Banking.Application/Cas/SynchroniserConnexion.cs:163-167`, `GestionConnexions.cs:89` | Quand une seconde connexion à une banque déjà connectée revient, elle est révoquée en silence, sans prévenir l'utilisateur. RG-CNX-05 dit au contraire qu'on « lui propose de renouveler ». La vérification à l'ouverture n'a lieu que si le front envoie le code de la banque. |
| m23 | `Banking.Infrastructure/ModuleBanking.cs:43`, `ServiceDefaults/ExtensionsServiceDefaults.cs:51` | Le client HTTP règle un délai de 2 minutes, mais le pipeline standard coupe à 10 s par tentative et 30 s au total. Les 2 minutes ne servent donc jamais, et une page de 1 000 transactions doit arriver en 10 s. |
| m24 | `Banking.Infrastructure/SaltEdge/ClientSaltEdge.cs:239-241` | Seules `HttpRequestException` et l'expiration du délai sont traduites en panne du fournisseur. Une réponse illisible (`JsonException`) ou un corps coupé (`HttpIOException`) ne compte pas comme un échec (RG-SYN-08) : le compteur des 3 jours n'avance pas. |
| m25 | `Banking.Infrastructure/SaltEdge/OptionsSaltEdge.cs:16-28` | `AppId`, `Secret`, `CleCallbackPublique` et `AdresseCallbacks` ne sont pas exigés au démarrage, contrairement à ce que promet §8 de la stratégie. L'API démarre alors sans Salt Edge et refuse tous les callbacks, sans bruit. |
| m26 | `Banking.Application/Cas/SynchroniserConnexion.cs:228` | À confirmer auprès de Salt Edge. Si un paiement en attente garde son identifiant en devenant comptabilisé, la lecture `from_id = curseur` ne le relit jamais, alors que Ledger le voit disparaître des attentes. |

#### Ledger

| N° | Où | Constat |
|---|---|---|
| m27 | `Ledger.Application/Cas/Statistiques.cs:157`, `:161`, `:172` | **Confirmé (E3)** : `mois=9999-12` et `debut=9999-01-01&fin=9999-12-31` donnent une réponse 500, car `DateOnly.AddMonths` lève une exception. `/v1/paiements`, aux mêmes dates, répond 200. |
| m28 | `Ledger.Application/Cas/GestionPaiements.cs:224` | `RegleDto` ne donne que la clé interne (`id:…` ou `lib:…`), pas le nom du marchand, et la table des règles ne garde pas ce nom. L'écran « mes règles » (RG-CLA-06) ne peut rien afficher de lisible. |
| m29 | `Ledger.Infrastructure/ModuleLedger.cs:52` | Une seule file séquentielle, `ledger-paiements`, reçoit les paiements de tous les utilisateurs. Le premier import d'un utilisateur (des dizaines de paquets de 500) fait attendre tous les autres. Un paquet en échec bloque la file pendant ses reprises (1 s, 5 s, 30 s). Le débit global a un plafond. |
| m30 | `Ledger.Domain/Paiement.cs:148` | La catégorie choisie sur un paiement en attente se perd dans deux cas : quand le paiement comptabilisé arrive lors d'une synchronisation suivante, ou quand un paquet repart en reprise planifiée, ce qui casse l'ordre de la file. RG-SYN-06 demande pourtant de la garder. |

#### Notifications

| N° | Où | Constat |
|---|---|---|
| m31 | `Notifications.Application/Cas/Emails.cs:61` | « expire dans 7 jours » est écrit en dur. C'est faux si l'alerte part à J-5, par exemple pour une connexion récente ou après une vérification manquée. |

#### Tests

| N° | Où | Constat |
|---|---|---|
| m32 | `IntegrationTests/Banking/ConnexionsTests.cs:64-82` | Le test compte les créations et suppressions de clients sur le faux Salt Edge, qui est partagé par tous les tests, alors que les classes de tests tournent en parallèle. Le test échoue si un autre test crée un client pendant sa fenêtre : il est instable. |
| m33 | `IntegrationTests/Ledger/StatistiquesTests.cs:56-58` | Le test vérifie des dates fixes (octobre et novembre 2026) dans une fenêtre glissante de 12 mois : il échouera à partir du 01/10/2027. |
| m34 | `tests/` | Il manque des tests là où les essais ont trouvé des défauts : la suppression pour inactivité de bout en bout (C1), les déplacements concurrents de catégories (m1), les faux abonnements d'un marchand fréquent (M1), les dates extrêmes (m27), les codes de validation (m16), la réclamation du planificateur (m19), et `Calendrier.ProchaineHeureParis` aux changements d'heure. |

#### CI et dépôt

| N° | Où | Constat |
|---|---|---|
| m35 | `.github/workflows/ci.yml` | La CI n'a jamais tourné : il n'y a ni dépôt git ni dépôt GitHub. CodeQL, gitleaks, le SBOM et la construction de l'image ne sont donc pas vérifiés. Les empreintes des 5 actions sont conformes (E8). |
| m36 | `.github/dependabot.yml:8-10` | Seuls `Microsoft.*` et `System.*` sont groupés. Les mises à jour arriveront donc séparément, et pourront être incohérentes entre elles : les 4 paquets WolverineFx (dont le schéma est figé, m4), Npgsql et son fournisseur EF, et OpenTelemetry. |

#### Keycloak

| N° | Où | Constat |
|---|---|---|
| m37 | `keycloak/walletflow-realm.json:42-44` | Le SMTP du realm a `"auth": "false"` écrit en dur, et TLS est coupé par défaut. Impossible d'utiliser un SMTP authentifié sans modifier le realm. Si les variables manquent, les e-mails de vérification et de réinitialisation partent en clair. Côté API, au contraire, STARTTLS est imposé. |
| m38 | `keycloak/walletflow-realm.json:6`, `Docs/security-strategy.md:23` | L'inscription est ouverte, sans protection anti-robots ni limite. La menace M6 « inscription en masse » renvoie à §6 et §7, qui n'en parlent pas. Risques : des comptes créés en masse, et des e-mails de vérification envoyés à des tiers, ce qui nuit à la réputation du domaine d'envoi. |
| m39 | `keycloak/walletflow-realm.json` | Les événements Keycloak ne sont pas activés : ni connexions, ni échecs, ni actions d'administration. Aucune trace des authentifications, pour une application financière. |

### 5.4 Infos

#### Base de données

| N° | Où | Constat |
|---|---|---|
| i1 | `Docs/merise/mpd.sql:152` | La base accepte toute couleur hexadécimale, alors que le code impose la palette. La défense en profondeur n'est que partielle. |
| i2 | `database/dev/preparer-base-locale.sh:12` | Le nom de la base est inséré dans le SQL tel quel (script de développement seulement). |

#### Migrateur, hôte et socle commun

| N° | Où | Constat |
|---|---|---|
| i3 | `Database/Migrateur.cs:147` | `int.Parse` dans l'initialiseur statique : un nom de script mal formé fait échouer tout le type (`TypeInitializationException`). Deux scripts au même numéro ne sont pas détectés. |
| i4 | `Database/Migrateur.cs:49` | Le déverrouillage dans `finally` peut masquer l'exception d'origine. |
| i5 | `Api/appsettings.json:12` | `AllowedHosts` vaut `*`. |
| i6 | `Api/appsettings.json:7` | `Microsoft.EntityFrameworkCore.Update` est réglé sur `Critical`, ce qui masque les échecs d'écriture d'EF. Ce choix n'est pas documenté. |
| i7 | `Api/WalletFlow.Api.csproj:3` | `UserSecretsId` vaut `walletflow-api` au lieu d'un GUID : collision possible avec un autre projet local. |
| i8 | `Api/Socle/Securite.cs` | Le client émetteur du jeton (`azp`) n'est pas contrôlé : un jeton d'un autre client du realm, portant la même audience, serait accepté. C'est de la défense en profondeur. |
| i9 | `Api/Socle/Persistance.cs:40` | Le planificateur est retrouvé en résolvant tous les `IHostedService`. |
| i10 | `BuildingBlocks.Infrastructure/Http/Metadonnees.cs:14` | `LimitesDebit.Generale` n'est jamais utilisée. |
| i11 | `BuildingBlocks.Infrastructure/Planification/PlanificateurTaches.cs:57`, `:82` | Les exceptions sont filtrées par leur type plutôt que par le jeton d'annulation. Le risque est faible, car aucune tâche ne fait d'appel HTTP. |
| i12 | `PlanificateurTaches.cs:122`, `BuildingBlocks/Valeurs/DatesParis.cs:6` | Le fuseau de Paris est chargé à deux endroits. |
| i13 | `BuildingBlocks/Valeurs/Textes.cs:10` | `Enregistrable` ne retire pas les caractères de mise en forme (par exemple U+202E, qui inverse le sens du texte) : des noms trompeurs peuvent apparaître dans les e-mails. |
| i14 | `BuildingBlocks/Valeurs/Textes.cs:36` | `Couper` lève une exception si la longueur vaut 0. |
| i15 | `BuildingBlocks.Infrastructure/Http/ResultatsHttp.cs:32` | Un détail nommé `code` écraserait le code de l'erreur. |

#### Users

| N° | Où | Constat |
|---|---|---|
| i16 | `Users.Infrastructure/Persistance/RegistreUtilisateurs.cs:56` | `LireTousAsync` garde une connexion ouverte pendant tout le parcours des utilisateurs. |

#### Banking

| N° | Où | Constat |
|---|---|---|
| i17 | `Banking.Infrastructure/Messagerie/Gestionnaires.cs:51` | `ConnexionCreee` est journalisé avec `Guid.Empty` quand l'identifiant manque. |
| i18 | `Banking.Infrastructure/Http/CallbacksSaltEdge.cs:25`, `:56` | Un corps de plus de 64 Ko est journalisé comme « signature absente ou invalide ». |
| i19 | `Banking.Infrastructure/Http/PointsEntreeBanking.cs:62` | `ConnexionRenouvelee` est journalisé à l'ouverture de l'écran, et non au renouvellement effectif. |
| i20 | `Banking.Application/Cas/VerifierConnexion.cs:26-34` | L'alerte de consentement expiré porte la date de fin prévue, même si le consentement a été révoqué plus tôt (RG-ALE-05). |
| i21 | `Banking.Domain/Connexion.cs:80` | `Renouveler` laisse une connexion en erreur dans cet état jusqu'à la synchronisation suivante. |
| i22 | `Banking.Application/Cas/SynchroniserConnexion.cs:193` | Un compte à la devise invalide est ignoré, donc un compte existant passe à tort pour « clos ». |
| i23 | `Banking.Application/Cas/GestionConnexions.cs:69`, `:75` | Les comptes sont triés selon la culture du serveur (`StringComparer.CurrentCulture`). |
| i24 | `Banking.Infrastructure/SaltEdge/ModelesSaltEdge.cs:21-23` | `ErreurSaltEdge` et `DetailErreurSaltEdge` ne sont jamais utilisés : du code mort. |
| i25 | `Banking.Infrastructure/Persistance/Depots.cs:113-121` | Deux commentaires de classe sont empilés au-dessus de `ConnexionsBancaires`, et `ComptesBancaires` n'en a aucun. |
| i26 | `Banking.Infrastructure/SaltEdge/ClientSaltEdge.cs:23` | `reponse!` : une réponse vide lève `NullReferenceException`. |
| i27 | `Banking.Infrastructure/Messagerie/Gestionnaires.cs:23-24` | Une synchronisation déjà en cours part en file d'erreur après environ 21 minutes de reprises ; le signal est perdu jusqu'à la vérification du lendemain. |
| i28 | `Banking.Application/Cas/GestionConnexions.cs:162-182` | Un client Salt Edge peut rester orphelin : en cas d'arrêt entre sa création et son enregistrement, ou si la suppression de rattrapage échoue. |
| i29 | `Ledger.Application/Cas/EnregistrerPaiements.cs:139` | Un montant hors bornes est ignoré sans aucun journal, alors que le curseur de Banking a déjà avancé : le paiement est perdu en silence. |

#### Ledger

| N° | Où | Constat |
|---|---|---|
| i30 | `Ledger.Application/Cas/EnregistrerPaiements.cs:152` | `Libelle[..2000]` peut couper un caractère codé sur deux unités UTF-16. C'est aussi redondant, puisque Banking coupe déjà le libellé avec `Textes.Couper`. |
| i31 | `Ledger.Application/Cas/GestionCategories.cs:39` | Les catégories sont triées selon la culture du serveur, alors que les statistiques, les règles et les abonnements le sont en ordinal : l'ordre change selon l'écran. |
| i32 | `Ledger.Application/Cas/Statistiques.cs:154`, `GestionCategories.cs:130` | Deux messages trompeurs. Un mois mal formé reçoit « pas les deux ». Une catégorie déplacée sous elle-même reçoit `parent-introuvable`. |
| i33 | `Ledger.Application/Cas/Statistiques.cs:132` | La répartition renvoie aussi les catégories dont le total est nul ou négatif (avec `Part` à null), alors que RG-STA-03 les écarte. Le front devra filtrer, et ce n'est documenté nulle part. |
| i34 | `Ledger.Domain/Marchand.cs:66`, `GestionCategories.cs:166` | Trois façons de retirer les accents : ces deux fonctions et la collation ICU de la base. Elles peuvent diverger, par exemple sur ß et ss. |
| i35 | `Ledger.Application/Cas/GestionPaiements.cs:193-197`, `Notifications.Application/Cas/GestionAlertes.cs:106`, `:130` | Les curseurs de pagination sont codés deux fois, sous des formats différents. |
| i36 | `Ledger.Domain/Marchand.cs:30`, `:79` | La clé marchand `id:` est coupée à 200 caractères : deux marchands peuvent partager la même clé au-delà de 197 caractères. |
| i37 | `Ledger.Application/Cas/EnregistrerPaiements.cs:212`, `Subscriptions.Application/Cas/GestionAbonnements.cs:126` | L'export charge tous les paiements en mémoire, et l'export des abonnements lance une requête par abonnement. |
| i38 | `Ledger.Infrastructure/Persistance/Depots.cs:49` | Après un remplacement de catégorie, les paiements déplacés gardent la source « défaut », même s'ils sont rangés dans une catégorie de l'utilisateur. |
| i39 | `Docs/merise/mpd.sql:166`, `Ledger.Domain/Categorie.cs:34` | Les catégories système utilisent une palette, celles de l'utilisateur une autre. |

#### Subscriptions

| N° | Où | Constat |
|---|---|---|
| i40 | `Subscriptions.Infrastructure/Messagerie/Gestionnaires.cs:29` | Le contrôle quotidien d'activité envoie un message par utilisateur, même à ceux qui n'ont aucun abonnement. |
| i41 | `Subscriptions.Domain/Abonnement.cs:124-125` | `NormaliserNom` a deux commentaires. |
| i42 | `Subscriptions.Domain/Abonnement.cs:60` | Si le nom du marchand est vide ou contient un caractère de contrôle, l'abonnement prend pour nom la clé interne (`lib:…` ou `id:…`). |
| i43 | `Subscriptions.Domain/Detecteur.cs:70-90` | La détection est relancée à chaque paquet, sur 25 mois. Son résultat dépend de l'ordre des paquets, et son coût croît en O(n²·k) chez un marchand très fréquent. |
| i44 | `Ledger.Contracts/Evenements.cs:24` | Subscriptions lit l'historique de Ledger en direct (`IHistoriqueDebits`) : chaque message occupe deux connexions. |

#### Notifications

| N° | Où | Constat |
|---|---|---|
| i45 | `Notifications.Infrastructure/Messagerie/Gestionnaires.cs:71-74` | `GestionnairePurge` crée sa propre portée d'injection : c'est inutile, et les autres gestionnaires ne le font pas. |
| i46 | `Notifications.Infrastructure/Emails/Envois.cs:81` | Une adresse invalide fait lever `MailboxAddress.Parse` : le message est repris, puis part en file d'erreur. |
| i47 | `Notifications.Application/Cas/Emails.cs:75` | L'e-mail d'inactivité dit « Vous ne vous êtes pas connecté » : une tournure au masculin. |

#### Tests

| N° | Où | Constat |
|---|---|---|
| i48 | `IntegrationTests/` | Les vérifications négatives attendent un délai fixe (de 500 ms à 13 s) : c'est lent, et elles peuvent passer à tort si le traitement est plus lent que prévu. |
| i49 | `IntegrationTests/Notifications/OptionsEmailsTests.cs` | Ce test unitaire est rangé parmi les tests d'intégration. |
| i50 | `IntegrationTests/Schema/SchemaTests.cs:122`, `:146` | `LireColonnesAsync` ne transmet pas le jeton d'annulation, et `DossierDepot` reprend `ContratApiTests.Dossier` (`IntegrationTests/Contrat/ContratApiTests.cs:39`). |
| i51 | `IntegrationTests/Users/ProfilTests.cs:11` | Le commentaire de classe garde « Phase 2 : », et des méthodes privées sont intercalées entre les tests. |
| i52 | `tests/WalletFlow.Subscriptions.UnitTests/CalendrierTests.cs` | Ce fichier teste le calendrier du détecteur, et non `BuildingBlocks.Calendrier` : le nom trompe. |
| i53 | `tests/WalletFlow.Ledger.UnitTests/ConversionTests.cs` | Les classes de tests de Ledger, Subscriptions et Notifications n'ont pas de commentaire de classe. Le test de `Statistiques.Total` est rangé dans ce fichier. |
| i54 | `IntegrationTests/Securite/IsolationTests.cs` | Seules les routes `{id}` sont couvertes. Le remplacement d'une catégorie par celle d'un autre utilisateur n'est pas testé. |

#### CI, dépôt et configuration

| N° | Où | Constat |
|---|---|---|
| i55 | `.github/workflows/ci.yml:57-58` | L'étape « paquets vulnérables » fait double emploi avec NuGetAudit. Aucun travail de la CI ne valide le realm Keycloak. |
| i56 | `.gitignore:16` | L'entrée `mails/` est périmée, et `.DS_Store` manque. |
| i57 | `.editorconfig:84-117` | La section des tests coupe environ 33 règles avec une seule justification générale. |
| i58 | `database/perf` | Le SQL des mesures est écrit à la main, et non repris de celui que génère EF : il peut s'en écarter. |

#### Keycloak

| N° | Où | Constat |
|---|---|---|
| i59 | `keycloak/walletflow-realm.json:14` | La politique de mot de passe n'interdit ni le nom d'utilisateur, ni l'e-mail, ni les mots de passe compromis. RG-USR-02 reste respectée. |
| i60 | `keycloak/walletflow-realm.json:5`, `:57` | `sslRequired` vaut `external` ; en production, mieux vaut `all`. La redirection utilise un schéma d'URI propre à l'application, alors que la RFC 8252 préfère un lien HTTPS revendiqué. |
| i61 | `keycloak/demarrer-keycloak-local.sh:42` | `--import-realm` ignore un realm existant : les changements du fichier versionné n'atteignent jamais un Keycloak déjà initialisé. |
| i62 | `keycloak/demarrer-keycloak-local.sh:9` | Le script prend le premier dossier `.outils/keycloak-*` trouvé. |

## 6. Incohérences entre les documents et le code

### 6.1 Constats propres aux documents

| N° | Gravité | Où | Le document dit | La réalité |
|---|---|---|---|---|
| D1 | m | `Docs/rapport-attaque.md:28-30` | La suppression pour inactivité est « Corrigé » | Le correctif échoue à chaque fois (C1), et aucun test ne le couvre |
| D2 | m | `Docs/adr/0001-monolithe-modulaire.md:15` | Une commande ou une requête par fichier, avec sa validation | Plusieurs cas par fichier (`GestionCategories.cs`, `GestionPaiements.cs`, `GestionConnexions.cs`, `GestionAbonnements.cs`…). L'écart n'est pas déclaré dans `ecarts-au-plan.md` |
| D3 | m | `Docs/adr/0003-keycloak-serveur-de-ressources.md:15` | Un client de service « aux droits limités à cette action » | `Docs/security-strategy.md:34` et le realm (`:125`, `:148`) lui donnent `manage-users`, c'est-à-dire tous les droits sur les comptes |
| D4 | m | `Docs/security-strategy.md:88` | Masquage automatique avec Microsoft.Extensions.Compliance.Redaction | Le paquet est référencé (`Api/WalletFlow.Api.csproj:25`) mais rien n'est configuré, et l'écart n'est pas déclaré. Risque immédiat faible : les messages du code n'emploient que des identifiants |
| D5 | m | `Docs/plan-d-attaque-backend.md:3`, `:94`, `:150` | « rien n'est codé » ; des décisions marquées **[À valider]** | Les sept phases sont faites, et ces décisions sont validées |
| D6 | i | `Docs/security-strategy.md:115` | La CI scanne l'image avec Trivy | Absent. L'écart est bien déclaré dans `ecarts-au-plan.md`, mais la stratégie n'a pas été mise à jour |
| D7 | i | `Docs/adr/0006-schema-en-sql-versionne.md:15` | L'outil sera « choisi en phase 1 (DbUp, Grate…) » | Un lanceur maison a été écrit, et `dbup-postgresql` reste déclaré sans usage (`Directory.Packages.props:57`) |
| D8 | i | `Docs/deploiement.md:13`, `:90` | Renvoie à « §10 » et « §9 » | Le document visé n'est pas nommé (il s'agit de la stratégie de sécurité) |
| D9 | i | `Docs/merise/mcd.md` | — | L'entité PRELEVEMENT (historique des montants, RG-ABO-04) manque, alors que le MLD l'a |
| D10 | i | `Docs/merise/mpd.sql` | — | La migration 001 vit dans `Docs/merise`, alors que 002 et 003 sont dans `database/migrations` |

### 6.2 Écarts déjà comptés dans la section 5

| Document | Le document dit | Constat |
|---|---|---|
| `Docs/security-strategy.md:65` (§6) | Un callback visant une connexion inconnue est « ignoré et journalisé » | m13 |
| `Docs/security-strategy.md:83` (§8) | L'application refuse de démarrer si un secret manque | m20, m25 |
| `Docs/security-strategy.md:89-92` (§9) | L'utilisateur figure dans le journal par son identifiant ; liste des événements à journaliser | m12, m13 |
| `Docs/security-strategy.md:23` (M6) | L'inscription en masse est traitée en §6 et §7 | m38 |
| `Docs/gestion-rules.md`, RG-RGPD-04 | Suppression après 24 mois d'inactivité | C1 |
| RG-ABO-03 | « ses paiements se suivent à intervalle régulier » | M1 |
| RG-CAT-03 | Pas plus de deux niveaux | m1 |
| RG-CNX-05 | L'application « lui propose de renouveler » | m22 |
| RG-SYN-06 | La catégorie choisie est conservée quand le paiement devient comptabilisé | m30 |
| RG-SYN-08 | Les échecs comptent pour les 3 jours | m24 |
| RG-CLA-06 | L'utilisateur peut consulter ses règles | m28 |
| RG-ALE-05 | Alerte « le jour où il expire » | i20 |
| RG-STA-03 | Les catégories au total nul ou négatif n'apparaissent pas | i33 |

## 7. Points forts

**Construction**

- Analyseurs au niveau maximal, avertissements traités en erreurs.
- Versions des paquets centralisées, fichiers de verrouillage, audit NuGet.

**Architecture**

- Frontières des modules vérifiées par ArchUnitNET.
- Couches hexagonales, contrats entre modules.
- Messagerie durable et idempotente.

**Base de données**

- RLS en plus des filtres EF.
- Clés étrangères composites.
- Limites tenues par des déclencheurs avec verrous consultatifs.
- 70 tests SQL du schéma.
- La garde de transaction refuse toute requête hors transaction.

**Salt Edge**

- Couche anti-corruption.
- Requêtes signées.
- Callbacks vérifiés (signature RSA, âge, taille, contrôle du client), puis état relu auprès de l'API.

**Sécurité de l'API**

- Jetons validés strictement, éprouvés par une batterie de jetons hostiles.
- Limites de débit, en-têtes de sécurité.
- Rôles de base au moindre privilège.

**Tests**

- Instantané du contrat OpenAPI.
- Balayage d'isolation sur toutes les routes `{id}`.
- Export et suppression RGPD vérifiés table par table.
- Vraie base PostgreSQL, courses provoquées avec `pg_sleep`.
- Faux Salt Edge et faux Keycloak.
- Tests par propriétés (CsCheck), campagnes de mutation.

**Livraison**

- Image « chiseled ».
- Actions épinglées par empreinte (vérifiées conformes).
- Permissions de la CI minimales.
- gitleaks, CodeQL et SBOM prévus.

**Documents**

- Règles de gestion précises.
- Stratégie de sécurité avec un modèle de menace.
- ADR.
- Registre honnête des écarts au plan.

## 8. Ordre de correction conseillé

1. **C1**, avec un test d'intégration de bout en bout.
2. **M2** : refuser un realm sans secret, et ajouter le contrôle en CI.
3. **M4** : régler la durée de conservation de la file d'erreur, et purger son contenu actuel.
4. **M3** : sortir les appels à Salt Edge des transactions.
5. **M1**, une fois RG-ABO-03 précisée.
6. Les mineurs confirmés par l'essai : m1, m15, m16, m17, m18, m27.
7. La traçabilité :
   - m12, m13 (journal de sécurité) ;
   - m39 (événements Keycloak) ;
   - D4 : configurer le masquage, ou retirer la promesse ;
   - m20, m25 (secrets exigés au démarrage).
8. Les tests : m32, m33, m34.
9. Les documents : D1 à D10.
10. Le reste, par module.

**Décisions qui te reviennent**

- La précision de RG-ABO-03 (M1).
- Une protection anti-robots à l'inscription (m38).
- Le choix de l'hébergeur de la base, à cause de `BYPASSRLS` (m2).
- La durée de conservation de la file d'erreur (M4).

## 9. Corrections du 13/12/2026

Tous les constats ont été traités en une passe. Chaque correctif a son test, et chaque test a été attaqué : une
mutation qui compile a été introduite dans le code corrigé, puis le test a dû échouer avant que le code soit
restauré. Toutes les mutations ont été détectées.

### 9.1 Bilan

| Gravité | Total | Corrigés | Corrigés en partie ou acceptés, avec leur raison | Non corrigeables ici |
|---|---|---|---|---|
| C | 1 | 1 | 0 | 0 |
| M | 4 | 4 | 0 | 0 |
| m | 44 | 44 | 0 | 0 |
| i | 67 | 61 | 6 (i6, i28, i37, i43, i44, i58) | 0 |
| **Total** | **116** | **110** | **6** | **0** |

### 9.2 Décisions

**Les tiennes**

- M1 : « un intrus par suite ». Une phrase a été ajoutée à RG-ABO-03.
- m22 : la tentative de seconde connexion est signalée au retour. `GET /v1/connexions` la renvoie pendant une heure.
- m38 : la limite par adresse IP est posée au proxy inverse, sans service tiers.

**Les miennes, à revoir si tu le souhaites**

| Sujet | Décision |
|---|---|
| File d'erreur (M4) | Messages effacés au bout de 30 jours, et à la suppression du compte qu'ils concernent |
| `BYPASSRLS` (m2) | Retiré : `walletflow_systeme` a des politiques RLS explicites |
| Migrations | Scripts 001 à 003 révisés sur place, faute de base de production ; ADR 0006 amendée |
| Base locale | `walletflow_dev` reconstruite ; l'ancienne est gardée sous le nom `walletflow_dev_avant_audit` |
| D10 | `mpd.sql` reste dans `Docs/merise` : c'est le script 001, en un seul exemplaire (ADR 0006) |
| D2, D3 | ADR 0001 et 0003 amendées ; écarts notés dans `ecarts-au-plan.md` |
| D4 | Paquet de masquage retiré, car il ne masquait rien ; promesse remplacée par ce qui est fait |
| i6 | Niveau `Critical` gardé pour `Microsoft.EntityFrameworkCore.Update` ; raison écrite dans `deploiement.md` §6 |
| i38 | Invariant tenu par la base : un paiement classé par défaut l'est dans une catégorie système |
| i23, i31 | Tris ordinaux partout |
| i59 | `notUsername` et `notEmail` dans le realm ; liste de mots de passe compromis posée au déploiement |
| i60 | `sslRequired` vaut `all` par défaut ; seul le script local passe `external` |

### 9.3 Critique et majeurs

| N° | Correction | Preuve |
|---|---|---|
| C1 | `walletflow_systeme` peut marquer `suppression_demandee_le`, avec sa politique RLS. Le profil est marqué avant l'effacement des modules | `RgpdTests.Un_compte_inactif_depuis_24_mois_et_prevenu_est_supprime_par_la_tache_quotidienne`, de bout en bout |
| M1 | Le détecteur tolère un seul intrus par suite. Contrepartie : deux abonnements au même prix chez le même marchand ne se distinguent plus d'achats fréquents | Six mois de courses simulées, tous les 3 ou 4 jours : aucun faux abonnement dans 74,6 % des historiques, un dans 18,6 %, deux dans 6,6 %, trois dans 0,2 % (une douzaine avant). Café presque quotidien : 12 détections sur 300 années simulées |
| M2 | L'import est refusé si le secret est absent, vide, court ou resté sous forme de texte de substitution. Un contrôle après import existe, et la CI relit le realm importé | Job `secrets` de la CI ; `keycloak/verifier-realm.sh` signale un secret différent |
| M3 | Aucune transaction ouverte pendant un appel à Salt Edge. La synchronisation prend un bail (`synchro_bail_jusqu_au`), et un signal reçu en cours de route la relance (`synchro_redemandee`) | Pendant un appel suspendu, `pg_stat_activity` ne montre aucune transaction, et la connexion se lit, se modifie et se supprime |
| M4 | Colonne `expires` indexée, expiration à 30 jours, purge à la suppression du compte | Tests de purge ; recherche dans le corps des messages en échec |

### 9.4 Mineurs

| N° | Correction |
|---|---|
| m1 | Verrou des catégories à l'insertion et à la mise à jour ; test des déplacements croisés (E2a, E2b) |
| m2 | Rôles sans `BYPASSRLS`. Migrations appliquées sans erreur par un administrateur qui n'est pas superutilisateur (voir 9.6) |
| m3 | `walletflow_systeme` lit `users.utilisateur` colonne par colonne, sans l'e-mail |
| m4 | Un test compare les tables de Wolverine à celles qu'il attend |
| m5 | `verifier` ne crée plus rien et contrôle l'empreinte des scripts déjà appliqués |
| m6 | `/sante/*` est hors de la redirection HTTPS |
| m7 | Valeurs en `.invalid` et `AllowedHosts=*` refusées hors développement |
| m8 | Code Wolverine généré d'avance ; la CI vérifie qu'il est à jour |
| m9 | Réseaux du proxy en notation CIDR (`Proxy:Reseaux`) |
| m10 | Limite à part pour les callbacks |
| m11 | Chaque opération coûteuse a son compteur |
| m12 | Identifiant de l'utilisateur au journal ; refus 429 noté une fois par minute (course corrigée, voir 9.5) |
| m13 | 403 pour authentification trop ancienne, callback d'un client inconnu et suppression pour inactivité journalisés |
| m14 | `/sante/pret` exige la dernière migration |
| m15 | Contrainte nommée dans chaque refus d'un déclencheur ; 40P01 et 40001 deviennent un 409 avec son code |
| m16 | Chaque règle de validation a son code ; un test les passe toutes en revue par réflexion |
| m17 | JSON illisible ou champ du mauvais type : 400 avec son code |
| m18 | Champ obligatoire absent : refusé |
| m19 | Bail du planificateur ; une exécution interrompue est reprise 15 minutes plus tard |
| m20, m25 | Options exigées au démarrage hors développement ; la CI vérifie le refus de démarrer |
| m21 | Limite de 5 connexions vérifiée sous verrou, avant l'appel au fournisseur |
| m22 | `connexion.tentative_doublon_le`, renvoyée par `GET /v1/connexions` |
| m23 | Délais HTTP alignés ; `EXTEXP0001` justifié dans le code et couvert par un test |
| m24 | `JsonException` et `HttpIOException` deviennent une panne du fournisseur |
| m26 | Lecture reprise au plus petit identifiant encore en attente du compte (`attente_plus_ancienne`) |
| m27 | Dates extrêmes : 400 au lieu de 500 |
| m28 | `regle_classement.nom_marchand`, renvoyé par l'API |
| m29 | Files des paiements réparties par utilisateur : un premier import ne retient plus les autres. Le test échoue par hasard environ une fois sur 15 625 |
| m30 | Table `choix_attente` : le choix survit au paiement en attente |
| m31 | Date en toutes lettres dans l'e-mail |
| m32, m33, m34 | Tests isolés du faux fournisseur partagé, dates relatives, tests ajoutés là où les essais avaient trouvé des défauts |
| m35 | La CI tourne sur GitHub depuis le 13/12. Tous ses jobs, dont `image`, réussissent depuis le 14/12 (voir 9.10) |
| m36 | Groupes Dependabot |
| m37 | SMTP du realm : STARTTLS et authentification par défaut (`KC_SMTP_*`) |
| m38 | `keycloak/nginx-exemple.conf` : 5 envois par minute et par adresse IP sur les formulaires d'inscription et de mot de passe |
| m39 | Événements de connexion et d'administration gardés 6 mois, hors du journal du serveur |

### 9.5 Infos

| N° | Traitement |
|---|---|
| i1, i39 | La contrainte `CHECK` de la base reprend la palette du code ; couleurs système tirées de la palette |
| i2 | Nom de base passé par une variable psql |
| i3, i4 | `TryParse` et détection des doublons ; le déverrouillage ne masque plus l'exception d'origine |
| i5 | `AllowedHosts=*` refusé hors développement |
| i6 | **Accepté** : niveau gardé ; un refus attendu devient un 409, une erreur inattendue est journalisée une fois (`deploiement.md` §6) |
| i7 | `UserSecretsId` est un GUID |
| i8 | `azp` contrôlé (`Keycloak:ClientsAutorises`) ; jeton d'un autre client et jeton sans client refusés |
| i9 | Le planificateur est enregistré une fois et retrouvé directement |
| i10 | `LimitesDebit.Generale` retirée |
| i11 | Filtres sur le jeton d'annulation ; un délai dépassé n'est plus pris pour un arrêt |
| i12 | Un seul fuseau de Paris (`DatesParis.Fuseau`) |
| i13 | Caractères de sens d'écriture retirés. Avant la correction, un IBAN coupé par U+2066 échappait au masquage |
| i14 | `Couper` accepte une longueur nulle |
| i15 | Les clés de détail réservées (`code`, `type`, `title`, `status`, `detail`, `instance`) sont refusées |
| i16, i40 | Liste des utilisateurs actifs lue d'un coup, par Subscriptions lui-même. Subscriptions ne dépend plus de Users |
| i17 | Plus de `Guid.Empty` au journal |
| i18 | Corps trop grand : 413, journalisé comme tel |
| i19 | Renouvellement journalisé quand il a lieu |
| i20 | L'alerte porte la date de révocation |
| i21 | Une connexion renouvelée redevient active |
| i22 | Un compte à la devise illisible ne passe plus pour clos |
| i23, i31 | Tris ordinaux |
| i24 | Code mort retiré |
| i25 | Commentaires de classe remis en ordre |
| i26 | Réponse vide : panne du fournisseur, sans `NullReferenceException` |
| i27 | Couvert par M3 : le signal reçu en cours de synchronisation n'est plus perdu |
| i28 | **En partie** : client en trop supprimé quand c'est possible. Sinon, il reste chez le fournisseur un client vide, sans donnée (commenté dans `GestionConnexions`) |
| i29 | Paiements hors bornes journalisés (événement 3001) |
| i30 | Libellé coupé sans casser un caractère |
| i32 | Messages d'erreur exacts (`parent-invalide`) |
| i33 | Conforme à RG-STA-03 : hors de la répartition, présentes dans le détail sans part ; commenté |
| i34 | Noms réservés comparés par la collation de la base. `Aßurances` est refusé, et un nom que la base distingue est accepté |
| i35 | Un seul codage des curseurs de pagination (`CurseurPage`) |
| i36 | Clé longue remplacée par son empreinte SHA-256 : plus de collision |
| i37 | **En partie** : export des abonnements en deux requêtes. Export des paiements gardé en mémoire : requête sans suivi, limitée à 10 par heure. Le flux a été écarté, car la transaction RLS se fermerait avant la fin de l'écriture |
| i38 | Invariant tenu par un déclencheur de la base |
| i41, i42 | Commentaire en double retiré ; nom par défaut « Abonnement » au lieu de la clé interne |
| i43 | **Accepté** : environ 0,2 ms par débit du marchand, croissance linéaire (760 débits : 150 ms ; 9 120 débits : 1,8 s), seulement pour les marchands du paquet. L'algorithme réglé pour M1 n'est pas touché |
| i44 | **Accepté** : frontière de module ; une connexion de plus pendant le message |
| i45, i46 | Pas de portée d'injection en trop. Une adresse illisible abandonne l'e-mail sans reprise, et l'abandon est journalisé (événement 3101) |
| i47 | « Votre compte WalletFlow n'a pas été utilisé… » : plus de tournure au masculin |
| i48 | Les vérifications négatives attendent que Wolverine ait traité les messages concernés, au lieu d'un délai fixe |
| i49 | Test déplacé dans les tests unitaires de Notifications |
| i50 | Jeton d'annulation transmis ; racine du dépôt partagée (`Outils.DossierDepot`) |
| i51 | Commentaire de classe corrigé ; méthodes privées en fin de classe |
| i52 | `DetecteurCalendrierTests` |
| i53 | Commentaire de classe pour chaque classe de tests ; `StatistiquesTests` à part |
| i54 | Remplacement par la catégorie d'un autre utilisateur testé |
| i55 | Étape en double retirée ; audit NuGet explicite (`NuGetAuditMode=all`) ; job `realm` en CI |
| i56 | `mails/` retiré, `.DS_Store` ajouté |
| i57 | Les tests suivent maintenant toutes les règles sauf six, chacune avec sa raison ; les quelques cas trouvés ont été corrigés |
| i58 | **En partie** : chaque mesure cite la méthode C# qu'elle recopie ; deux écarts avec EF corrigés, puis mesure relancée. Le SQL reste une copie à la main |
| i59 | `notUsername` et `notEmail` ; une adresse e-mail donnée comme mot de passe est refusée |
| i60 | `sslRequired: all` (HTTP refusé : « HTTPS required ») ; lien HTTPS revendiqué prévu par `KC_MOBILE_REDIRECT_URI` |
| i61 | Le script local signale un realm déjà présent et propose `--reinitialiser` ; la procédure de production est documentée |
| i62 | Version de Keycloak fixée (`KC_VERSION`, 26.8.2) ; refus si elle manque |

**Documents** : D1 (rapport d'attaque corrigé), D2 (ADR 0001), D3 (ADR 0003), D4 (stratégie §9 et paquet retiré),
D5 (plan), D6 (stratégie §12), D7 (ADR 0006, `dbup-postgresql` retiré), D8 (renvois nommés), D9 (PRELEVEMENT et
CHOIX_ATTENTE dans le MCD), D10 (ADR 0006). Le MLD a été comparé, colonne par colonne, au schéma d'une base migrée : il
n'y a plus d'écart.

### 9.6 Défauts trouvés pendant les corrections

| Défaut | Comment il a été trouvé | Correction |
|---|---|---|
| Tâches planifiées (singletons) gardant un `IMessageBus` de portée racine | Validation des portées activée dans les tests | `PublicationPlanifiee` : une portée par publication |
| Migration 002 refusée à un administrateur non superutilisateur : `REVOKE` exécuté avant `SET ROLE` | Grappe PostgreSQL 18 jetable, migrations appliquées par un rôle `CREATEROLE` sans superutilisateur | Révocation faite par le propriétaire. Ensuite : 001 à 003 appliqués, `verifier` à jour, réapplication sans effet, 88 tests SQL sur 88 |
| Deux refus 429 simultanés écrivaient chacun leur ligne au journal | Suite complète : 2 lignes au lieu d'une | Réservation atomique de la minute. Nouveau test de 16 refus simultanés ; l'ancienne logique y écrit 8 lignes |
| Le premier test d'i34 ne détectait pas la mutation (« ı » n'est pas ramené à « i ») | Mutation non détectée | Cas remplacé par U+0947, que la base distingue et que l'ancien code effaçait |
| Code Wolverine généré périmé après le changement d'une signature | Compilation en échec | Procédure écrite dans `deploiement.md` §5 |
| Une synchronisation redemandée repartait de la connexion chargée au premier passage, sans voir ce qui avait changé en base entre-temps | Analyse du premier échec de la CI, reproduit en local en retardant de 3 s la reprise du bail. Ce n'était pas la cause de cet échec : voir la ligne suivante | Chaque nouveau passage relit la connexion en base (`RelireConnexionAsync`). Nouveau test qui provoque ce croisement à coup sûr : sans la relecture, il échoue |
| La fin du consentement, relue chez le fournisseur avec des fractions de microseconde que la base ne garde pas, passait pour un renouvellement à chaque synchronisation : les échecs étaient oubliés et la connexion ne passait jamais en erreur | Deux exécutions de la CI en échec sous Linux. Invisible sous macOS, dont l'horloge s'arrête à la microseconde. Reproduit en local en donnant au faux fournisseur des dates à 100 ns près | Renouvellement seulement si la fin recule d'au moins une seconde ; test unitaire de cette borne. Le faux Salt Edge renvoie toujours des dates à 100 ns près. L'ancienne règle et une borne stricte sont toutes deux détectées |
| Les demandes NuGet de Dependabot échouaient dès la restauration : fichiers de verrouillage incomplets (`NU1004`), et versions majeures qui mélangent deux générations de paquets (`NU1109` pour Wolverine 7) | Première exécution de la CI. Chaque demande rejouée sur une copie | Workflow `dependabot-verrouillage.yml`, qui régénère tous les fichiers puis relance la CI ; versions majeures ignorées. Sur une copie, après régénération, les demandes Npgsql 11 et paquets Microsoft 11 compilaient et passaient les 431 tests ; Wolverine 7 ne compile pas (`MultipleHandlerBehavior` a disparu) |
| Un test comptait toutes les requêtes du faux Salt Edge, que les classes de tests partagent en tournant en parallèle | Échec dans 2 passages sur 3 de la suite complète | Le test ne regarde plus que son propre utilisateur. Une mutation qui appelle le fournisseur avant de refuser le code est détectée |

### 9.7 Essais rejoués

| Essai | Résultat |
|---|---|
| Suites de tests | 233 unitaires, 37 d'architecture, 162 d'intégration (contrat OpenAPI compris), 88 SQL : tous passent. Suite complète rejouée 7 fois, dont 2 limitées à 2 processeurs : 432 tests sur 432 à chaque fois |
| Compilation et format | Release : 0 avertissement, 0 erreur ; `dotnet format --verify-no-changes` : aucun écart |
| Code Wolverine | Régénéré : identique au code versionné (22 fichiers) |
| Keycloak 26.8.2 jetable | Realm importé. Réglages relus par `verifier-realm.sh`, qui signale un `sslRequired`, un SMTP et un secret différents de ceux attendus. HTTP refusé. Adresse e-mail refusée comme mot de passe. Secret erroné : enregistré comme événement, absent du journal du serveur. `--reinitialiser` et l'avertissement de realm déjà présent vérifiés |
| Portabilité des migrations | Voir 9.6 |
| Un million de paiements | 9 requêtes mesurées. Exemples : première page 0,3 ms, page au milieu de l'historique 0,1 ms, export de 104 500 paiements 56 ms |
| Caractères cachés | Aucun caractère de sens d'écriture dans le dépôt |

### 9.8 Ce qui reste

- **Versions majeures** : Wolverine 7, Npgsql 11 et les paquets Microsoft 11 restent à faire, chacune comme une
  migration. Leurs demandes Dependabot sont fermées. Wolverine 7 demande des changements de code.
- Au déploiement : déposer la liste de mots de passe compromis ; passer à un lien HTTPS revendiqué dès qu'un domaine
  existe.
- Salt Edge : vérifier les hypothèses de m26 et du faux fournisseur sur le bac à sable, une fois le compte créé.
- Poste local :
  - ton Keycloak local garde l'ancien realm. `keycloak/demarrer-keycloak-local.sh --reinitialiser` le recrée, et ses
    comptes de test sont alors perdus ;
  - `walletflow_dev_avant_audit` peut être supprimée quand tu veux.
- Décisions ouvertes : hébergeur (Q5), fournisseur d'e-mails (Q6), contrat Salt Edge.

### 9.9 Notes après corrections

Ce sont des estimations faites par l'auteur des corrections. Un nouvel audit indépendant devra les confirmer.

| Axe | Avant | Après | Ce qui retient la note |
|---|---|---|---|
| Qualité du code | 14 | 16 | Gros fichiers par ressource |
| Cohérence du code entre les pages | 15 | 16 | Quelques copies de SQL à la main (i58) |
| Qualité de l'architecture logicielle | 15 | 16 | Lecture directe de l'historique de Ledger par Subscriptions (i44) |
| Stratégie de sécurité | 14 | 16 | `manage-users` plus large que nécessaire |
| Cohérence de l'architecture pour ce genre de projet | 16 | 16 | — |
| **Moyenne** | **14,8** | **16** | |

### 9.10 Exécutions de la CI (13 et 14/12/2026)

| Job | Première exécution (13/12) | `main` au commit `ac48de9` (14/12) |
|---|---|---|
| `secrets`, `sbom`, `codeql` | Réussis | Réussis |
| `realm` | Réussi : le realm, importé dans un vrai Keycloak 26.8.2, est conforme | Réussi |
| `compilation-tests` | 429 tests sur 430. L'échec venait de la précision des dates du consentement (voir 9.6) | Réussi |
| `image` | Pas lancé : il attend la réussite des tests | Réussi : l'image démarre en production sur une base migrée, refuse de démarrer sans un secret et répond 401 sans jeton |

Les demandes de fusion :

| Demande | Contenu | Suite |
|---|---|---|
| n° 1, 2 et 4 | Versions majeures : Wolverine 7, Npgsql 11, paquets Microsoft 11 | Fermées |
| n° 3 | Meziantou.Analyzer 3.0.355. Retire aussi des fichiers de verrouillage une référence périmée à `Users.Contracts` | Fusionnée |
| n° 5 | Corrections de la synchronisation et du consentement, workflow de verrouillage | Fusionnée |
| n° 6 | Wolverine 6.68.4 ; le code Wolverine généré reste identique | Fusionnée |

Le workflow `dependabot-verrouillage.yml` a servi pour la première fois sur la n° 6 : il a régénéré les fichiers de
verrouillage et relancé la CI, qui a réussi. Après son commit, il faut redemander la mise à jour de la demande si `main`
a avancé. La commande `@dependabot recreate` est restée sans réponse sur la n° 6 ; `main` a donc été fusionnée à la main
dans sa branche.

### 9.11 Comptes rejoués dans un vrai Keycloak (16/12/2026)

Neuf tests (`ComptesKeycloakTests`) font passer un téléphone simulé par les pages de Keycloak 26.8.2 et l'API réelle :
inscription et e-mail de confirmation, règles de mot de passe, reconnexion, blocage après 5 échecs, refus faits au client
de l'application (PKCE, redirection, mot de passe direct), rafraîchissement, jeton du client de service, suppression. Ils
se lancent par `keycloak/tester-comptes.sh`, et dans le job `comptes` de la CI. Ce job n'a pas encore tourné sur GitHub :
son script a été exécuté sur le poste, avec une copie de Keycloak à la place du conteneur.

| Défaut trouvé | Correction |
|---|---|
| Après une suppression, un jeton d'accès encore valide recréait un profil vide avec l'adresse e-mail. Plus personne ne pouvait l'ouvrir, et il restait jusqu'à la suppression pour inactivité, au bout de 24 mois (RG-RGPD-02) | Avant de créer un profil, l'API demande à Keycloak si le compte existe encore : 403 `compte-supprime` sinon, 503 `compte-non-verifiable` si Keycloak ne répond pas |
| Le contrôle « aucune transaction ouverte » d'un test comptait aussi celles des autres tests, menés en parallèle sur la même base : environ 1 passage sur 6 échouait. Le test de synchronisation dont il reprend la requête avait la même faiblesse | Chaque test ne surveille que les requêtes de son module, hors lectures d'existence demandées par un autre. 13 passages de la suite complète réussis sur 13, dont 3 à 2 processeurs |

Mutations : 13 réglages du realm cassés un par un et 7 changements du correctif, tous détectés. Deux de ces derniers ne
l'étaient pas au premier essai ; les tests ont été complétés.

### 9.12 Analyse de l'image (16/12/2026)

Trivy 0.77.0 analyse l'image de production dans le job `image`. Essai sur le poste : 11 paquets Ubuntu, .NET 10.0.16 et
les 109 paquets de l'application sont reconnus. Aucun secret, aucune faille grave ou critique ; 24 signalements moyens
dans les paquets Ubuntu, sans correctif publié à cette date.

L'étape de la CI, exécutée telle quelle sur des copies piégées de l'image :

| Piège | Résultat |
|---|---|
| Npgsql 8.0.2, OpenSSL ancien | Arrêt, faille et version corrigée affichées |
| Jeton GitHub factice oublié dans l'image | Arrêt, sans afficher le jeton |
| Liste des paquets Ubuntu ou de l'application absente | Arrêt : Trivy ne voit pas le paquet attendu. Sans ce contrôle, l'étape réussissait |
| Archive de Trivy falsifiée | Arrêt avant de l'ouvrir |

Un passage chaque lundi (`ci-hebdomadaire.yml`) relance la CI sans nouvel envoi, sauf CodeQL.

Comme pour le job `comptes`, le premier passage sur GitHub reste à faire : l'essai a utilisé la version Mac de Trivy, et un
horaire ne s'essaie pas hors de GitHub.
