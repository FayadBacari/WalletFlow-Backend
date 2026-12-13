# Plan d'attaque — Backend

> Version 1, 11/12/2026. Document de stratégie écrit avant le code. Les sept phases sont livrées et les décisions marquées **[Validé]** ont été acceptées le 11/12/2026. Ce que le backend fait autrement est dans les [écarts au plan](ecarts-au-plan.md).

## 1. Ce que fait le produit

Une application qui analyse les dépenses d'un particulier à partir de ses comptes bancaires (Revolut en priorité, clients français).

| # | Fonctionnalité | Qui la fournit |
|---|---|---|
| F1 | Inscription, connexion | Keycloak |
| F2 | Connexion d'une banque, récupération des comptes et des paiements | Salt Edge (données brutes uniquement) |
| F3 | Classement automatique des paiements en catégories (Loyer, Courses, Épargne…) | Notre backend |
| F4 | Catégories créées par l'utilisateur | Notre backend |
| F5 | Changement de catégorie d'un paiement (et option « appliquer aux paiements similaires ») | Notre backend |
| F6 | Données du graphique : dépenses par catégorie et par période | Notre backend |
| F7 | Détection des paiements récurrents (abonnements) | Notre backend |
| F8 | Alerte : même abonnement prélevé deux fois sur une période | Notre backend |
| F9 | Alerte : hausse du prix d'un abonnement | Notre backend |
| F10 | Suppression du compte et export des données (RGPD) | Notre backend + Keycloak + Salt Edge |

Salt Edge ne sert **qu'à** récupérer les paiements. Toute l'intelligence (F3 à F9) est chez nous : c'est la valeur du produit.

## 2. Architecture logicielle

### 2.1 Le choix : un monolithe modulaire

Un seul service ASP.NET déployé, découpé à l'intérieur en **modules indépendants** qui ne se parlent que par des contrats publics et des événements.

Pourquoi pas des microservices : un seul développeur, un seul produit, pas de besoin de passage à l'échelle indépendant. Les microservices ajouteraient réseau, déploiements multiples et cohérence distribuée sans aucun gain. Le monolithe modulaire garde la même discipline de découpage, et un module pourra être extrait plus tard si un jour c'est utile.

Chaque module suit une **architecture hexagonale (Clean Architecture)** avec les patterns tactiques du **DDD** (agrégats, objets valeur, événements de domaine) là où il y a de vraies règles métier.

### 2.2 Les modules

| Module | Responsabilité | Données qu'il possède |
|---|---|---|
| **Users** | Profil applicatif lié au compte Keycloak, préférences, suppression et export RGPD | Utilisateur (identifiant Keycloak `sub`), préférences |
| **Banking** | Tout ce qui touche Salt Edge : client Salt Edge, connexions bancaires, consentement et son expiration, synchronisation. C'est la **couche anti-corruption** : aucun objet Salt Edge ne sort de ce module | Clients, connexions, comptes, état de synchronisation |
| **Ledger** | Le registre des paiements de l'utilisateur, les catégories, les règles de classement, les corrections, les statistiques du graphique | Paiements normalisés, catégories, règles, corrections |
| **Subscriptions** | Détection des paiements récurrents, abonnements, historique des prix, détection des doublons et des hausses | Abonnements, échéances, historique des montants |
| **Notifications** | Création, stockage et envoi des alertes (dans l'appli d'abord, e-mail ensuite) | Alertes, état lu / non lu |

### 2.3 Comment les modules se parlent

```
Salt Edge ──► Banking ──(PaiementsImportés)──► Ledger ──(PaiementsClassés)──► Subscriptions ──(DoublonDétecté / HausseDePrix)──► Notifications
```

- **Jamais** de lecture directe dans les tables d'un autre module, jamais de jointure SQL entre modules.
- Communication **asynchrone par événements d'intégration**, publiés via une **boîte d'envoi transactionnelle (outbox)** : l'événement est écrit dans la même transaction que les données, puis envoyé. Aucun événement perdu, aucun événement fantôme.
- Réception **idempotente (inbox)** : un événement reçu deux fois n'est traité qu'une fois.
- Quand un module a besoin d'une info d'un autre en lecture synchrone, il passe par une interface publiée dans le projet `Contracts` de l'autre module.

### 2.4 Structure d'un module

```
Modules/Ledger/
  Ledger.Domain          → agrégats, objets valeur, règles métier, événements de domaine. Aucune dépendance technique.
  Ledger.Application     → cas d'usage (une commande ou une requête = un fichier, en « tranches verticales »), ports (interfaces)
  Ledger.Infrastructure  → EF Core, adaptateurs, endpoints HTTP, configuration du module
  Ledger.Contracts       → seule partie visible des autres modules : événements d'intégration, interfaces de lecture
```

Les dépendances vont toujours vers l'intérieur : `Infrastructure → Application → Domain`. Elles sont vérifiées par des **tests d'architecture** qui cassent la compilation de la CI si quelqu'un triche.

### 2.5 Structure de la solution

```
WalletFlow/
  src/
    Host/WalletFlow.Api                 → point d'entrée : assemble les modules, middlewares, sécurité
    Aspire/WalletFlow.AppHost           → lance tout en local d'un clic : API, PostgreSQL, Keycloak, tableau de bord
    Aspire/WalletFlow.ServiceDefaults   → télémétrie, health checks, résilience communs
    BuildingBlocks/                     → noyau partagé minimal : Result, Money, identifiants typés, outbox, base des entités
    Modules/{Users,Banking,Ledger,Subscriptions,Notifications}/…
  tests/
    {Module}.UnitTests, {Module}.IntegrationTests
    WalletFlow.ArchitectureTests
    WalletFlow.ApiTests                 → bout en bout HTTP avec vrais conteneurs
  Docs/                                 → ce plan, règles de gestion, décisions d'architecture (ADR)
```

## 3. Choix techniques

| Domaine | Choix | Pourquoi |
|---|---|---|
| Plateforme | **.NET 10 (LTS)**, C# 14, ASP.NET Core | Version supportée à long terme |
| Style d'API | **Minimal APIs** regroupées par fonctionnalité | Léger, proche des tranches verticales |
| Base de données | **PostgreSQL 18** | Relationnel strict pour des données financières (transactions, contraintes, types `numeric` exacts), sécurité par ligne (RLS), partitionnement si le volume grossit. Tu l'utilises déjà |
| Isolation des modules en base | **Un schéma PostgreSQL par module** (`users`, `banking`, `ledger`…) dans une seule base | Frontières visibles jusque dans la base, une seule base à opérer |
| Base Keycloak | **Base PostgreSQL séparée** | Keycloak ne partage rien avec nos données |
| Accès aux données | **EF Core 10 + Npgsql** ; requêtes de lecture projetées sans suivi. Schéma tenu par des scripts SQL versionnés, pas par des migrations EF Core ([ADR 0006](adr/0006-schema-en-sql-versionne.md)) | Productif et typé, sans perdre la maîtrise du SQL (RLS, droits, contraintes) |
| Messagerie interne, outbox, tâches planifiées | **Wolverine** (licence MIT) avec stockage PostgreSQL **[Validé]** | Une seule bibliothèque pour les commandes, les événements, l'outbox, les reprises et les tâches planifiées. Remplace MediatR, MassTransit et Hangfire, dont les deux premiers sont devenus payants. Alternative : tout écrire nous-mêmes (plus de code à maintenir et à tester) |
| Validation | **FluentValidation** | Règles de validation lisibles et testables |
| Erreurs | **Pattern Result** dans le métier, **ProblemDetails (RFC 9457)** en sortie HTTP | Pas d'exception pour un refus métier, format d'erreur standard |
| Identifiants | **Identifiants typés** (`UserId`, `TransactionId`…), UUID v7 | Impossible de passer un `CategoryId` à la place d'un `UserId` ; UUID v7 triables donc bons pour les index |
| Argent | Objet valeur **`Money`** : `numeric(19,4)` + devise ISO 4217 | Jamais de `double` pour de l'argent |
| Client Salt Edge | Client HTTP typé + **Microsoft.Extensions.Http.Resilience** (reprises, disjoncteur, délais) | Salt Edge peut être lent ou indisponible : l'appli ne doit pas tomber avec |
| Documentation API | OpenAPI natif + interface **Scalar** | Contrat lisible, utilisé ensuite par le frontend |
| Versionnement API | **Asp.Versioning**, préfixe `/v1` | Le frontend mobile ne casse pas quand l'API évolue |
| Observabilité | **OpenTelemetry** (traces, métriques, logs) + tableau de bord **Aspire** en local | On voit chaque requête traverser les modules |
| Cache | **HybridCache** en mémoire au départ, Redis seulement si besoin mesuré | Pas d'infrastructure inutile |
| Conteneur | Image Docker « chiseled » (minimale) | Surface d'attaque réduite |

## 4. Keycloak

- Keycloak gère **inscription, connexion, mot de passe oublié, double authentification**. Le backend ne voit jamais de mot de passe.
- Le frontend utilisera le flux **Authorization Code + PKCE**. Le backend est un **serveur de ressources** : il valide le jeton JWT (signature, émetteur, audience, expiration) à chaque requête.
- La configuration du realm (clients, rôles, politique de mot de passe, durée des jetons) est **versionnée en JSON** dans le dépôt et importée automatiquement : Keycloak se reconstruit à l'identique en local, en test et en production.
- **Création du profil applicatif** à la première requête authentifiée (à partir du `sub` du jeton). Pas de synchronisation fragile entre Keycloak et notre base.
- **Suppression de compte** : supprime le compte Keycloak (API d'administration), le client Salt Edge, puis toutes nos données, dans une opération reprise automatiquement en cas d'échec partiel.

## 5. Intégration Salt Edge

- **Connexion d'une banque** : le backend crée le client Salt Edge, ouvre une session de connexion, le frontend affiche l'écran Salt Edge, Salt Edge nous rappelle (callback) quand c'est fini.
- **Callbacks** : authenticité vérifiée, message durable déposé immédiatement, réponse 200 rapide, traitement en arrière-plan qui relit l'état auprès de Salt Edge. Un callback rejoué ou falsifié est sans effet.
- **Import initial complet tout de suite** : beaucoup de banques limitent ensuite l'historique à 90 jours.
- **Synchronisation** : Salt Edge actualise une fois par jour sans nous prévenir. Une tâche planifiée relit les nouveaux paiements de chaque connexion chaque jour. Actualisation à la demande quand l'utilisateur ouvre l'appli, en respectant `next_refresh_possible_at`.
- **Paiements « en attente » puis « comptabilisés »** : un paiement en attente peut changer de montant ou disparaître. On le suit par son identifiant Salt Edge et on corrige sans créer de doublon.
- **Expiration du consentement** (environ 180 jours) : suivie, l'utilisateur est prévenu avant la coupure.
- **Bac à sable** : tous les tests d'intégration tournent contre un faux Salt Edge (WireMock) alimenté par des réponses réelles enregistrées depuis le bac à sable Salt Edge.

## 6. Le cœur métier

### 6.1 Classement des paiements (F3 à F5)

Ordre de priorité pour la catégorie d'un paiement :

1. **Correction manuelle** de l'utilisateur sur ce paiement : elle gagne toujours.
2. **Règle de l'utilisateur** (« tout ce qui vient de ce marchand va dans Sport »), créée quand il choisit « appliquer aux paiements similaires ».
3. **Correspondance par défaut** à partir du marchand et de la catégorie fournis par Salt Edge, ramenée à nos catégories.
4. Sinon : **« À classer »**.

Catégories : un jeu de catégories système (Loyer, Courses, Épargne, Transport…) plus les catégories de l'utilisateur, sur deux niveaux maximum. Supprimer une catégorie impose de dire où vont ses paiements.

### 6.2 Abonnements et alertes (F7 à F9)

- **Détection** : regrouper les paiements par marchand normalisé et devise, puis repérer une périodicité régulière (hebdomadaire, mensuelle, annuelle, avec une tolérance de quelques jours) et un montant stable. Seuils exacts à fixer dans les règles de gestion.
- **Statut** d'un abonnement : *détecté*, *confirmé* par l'utilisateur, *ignoré*. L'utilisateur garde la main.
- **Doublon** : deux prélèvements du même abonnement dans la même période attendue → alerte.
- **Hausse de prix** : montant supérieur au précédent au-delà d'une tolérance → alerte, avec l'ancien et le nouveau prix.
- Ces règles sont du **code métier pur**, testé par des tests unitaires et des **tests par propriétés** (on génère des milliers de séries de paiements aléatoires pour vérifier que l'algorithme ne se trompe jamais sur les cas limites : fins de mois, années bissextiles, week-ends, remboursements).

### 6.3 Isolation des données entre utilisateurs

C'est le risque n° 1 d'une appli financière : qu'un utilisateur voie les paiements d'un autre.

- Chaque table porte l'identifiant de l'utilisateur, filtré automatiquement dans chaque requête (filtres globaux EF Core).
- **En défense supplémentaire** : Row Level Security de PostgreSQL **[Validé]**, qui bloque au niveau de la base même si le code oublie un filtre.
- Un test automatique parcourt **tous** les endpoints et vérifie qu'aucun ne renvoie les données d'un autre utilisateur ni ne répond sans jeton.

## 7. Sécurité et RGPD

- OWASP API Security Top 10 comme liste de contrôle à chaque étape.
- HTTPS obligatoire, HSTS, CORS limité au frontend, en-têtes de sécurité, limitation du débit par utilisateur.
- **Aucune donnée personnelle dans les logs** : masquage automatique (Microsoft.Extensions.Compliance.Redaction).
- Secrets (clés Salt Edge, secret client Keycloak) : jamais dans le dépôt. Secrets utilisateur en local, coffre-fort en production.
- Chiffrement : disque chiffré chez l'hébergeur, plus chiffrement applicatif des champs les plus sensibles (IBAN, identifiants Salt Edge).
- RGPD : minimisation (on ne stocke que ce qui sert), durée de conservation définie, export des données, suppression complète, journal d'audit des actions sensibles. Salt Edge est sous-traitant : contrat de traitement des données (DPA) à signer. Une analyse d'impact (AIPD) est probablement nécessaire vu la nature des données.
- Hébergement en Union européenne (choix de l'hébergeur plus tard).

## 8. Qualité du code

### 8.1 Garde-fous automatiques

- `Directory.Build.props` commun : nullabilité stricte, **avertissements = erreurs**, analyse de code au niveau maximal.
- Analyseurs : Roslyn intégrés, **SonarAnalyzer.CSharp**, **Meziantou.Analyzer**.
- `.editorconfig` complet, `dotnet format` vérifié en CI.
- **Gestion centralisée des versions** de paquets (`Directory.Packages.props`) et fichiers de verrouillage.

### 8.2 Tests

| Niveau | Outils | Ce qu'on vérifie |
|---|---|---|
| Unitaires | xUnit v3, Shouldly | Règles métier, objets valeur, agrégats |
| Par propriétés | CsCheck | Algorithmes de détection et de classement sur des données générées |
| Intégration | Testcontainers (vrai PostgreSQL 18, vrai Keycloak), WebApplicationFactory | Persistance, migrations, sécurité, flux complets |
| Contrat Salt Edge | WireMock.Net | Notre client face aux vraies réponses Salt Edge, y compris erreurs et lenteurs |
| Architecture | ArchUnitNET | Couches et frontières entre modules respectées |
| Contrat d'API | Verify (instantanés) | Le document OpenAPI ne change pas sans qu'on le voie |
| Mutation | Stryker.NET | Les tests détectent vraiment les bugs du domaine (seuil minimal en CI) |

La couverture de code est un indicateur, pas un objectif. Comme pour WalletFlow : des tests verts ne prouvent rien, chaque étape est **attaquée** (entrées hostiles, concurrence, pannes de Salt Edge, données d'un autre utilisateur) avant d'être déclarée finie.

FluentAssertions et MediatR sont écartés : devenus payants en usage commercial.

### 8.3 Intégration continue (GitHub Actions)

Compilation, format, tests unitaires et d'intégration, tests d'architecture, analyse CodeQL, recherche de secrets (gitleaks), paquets vulnérables, scan de l'image Docker (Trivy), SBOM. Stryker la nuit.

### 8.4 Traçabilité des décisions

Chaque choix important est consigné dans une **ADR** (`Docs/adr/`) : contexte, décision, alternatives, conséquences.

## 9. Feuille de route du backend

Une étape à la fois, avec un arrêt pour ta relecture à la fin de chacune.

| Phase | Contenu | Livrable vérifiable |
|---|---|---|
| **0. Cadrage** | 0.1 Règles de gestion ([gestion-rules.md](gestion-rules.md)) et ADR ([adr/](adr/)) ; 0.2 MCD, MLD, MPD et tests SQL, une fois les règles validées | Documents validés par toi |
| **1. Socle** | Solution, Aspire (PostgreSQL + Keycloak en local), garde-fous qualité, CI, tests d'architecture, BuildingBlocks, outbox | `dotnet build` et CI verts, l'API démarre avec un health check |
| **2. Users + Keycloak** | Realm versionné, validation JWT, profil créé à la première requête, `/v1/me`, suppression de compte | Tests d'intégration avec un vrai Keycloak |
| **3. Banking (Salt Edge)** | Client résilient, connexion d'une banque, callbacks, import initial, synchro quotidienne et à la demande, consentement | Import complet depuis le faux Salt Edge, puis essai réel avec ton compte Revolut |
| **4. Ledger** | Paiements, catégories système et utilisateur, classement, corrections, règles, endpoints du graphique | Graphique alimentable par l'API |
| **5. Subscriptions** | Détection, confirmation, historique des prix, doublons, hausses | Tests par propriétés verts sur les cas limites |
| **6. Notifications** | Alertes dans l'appli, lu / non lu, e-mail via file d'attente | Une hausse de prix simulée produit une alerte |
| **7. Durcissement** | Export et suppression RGPD complets, revue de sécurité, index et test avec un million de paiements, observabilité, pipeline de déploiement | Rapport d'attaque de chaque module |

Le frontend ne commence qu'après ton autorisation.

## 10. Décisions

Plan validé le 11/12/2026.

| # | Question | Décision |
|---|---|---|
| Q1 | Nom du projet | WalletFlow, nom provisoire (celui du dossier) |
| Q2 | Wolverine ou messagerie maison | Wolverine ([ADR 0005](adr/0005-wolverine-messagerie-et-outbox.md)) |
| Q3 | Row Level Security PostgreSQL en plus des filtres applicatifs | Oui ([ADR 0002](adr/0002-postgresql-schema-par-module.md)) |
| Q4 | Méthode Merise (MCD, MLD, MPD) en phase 0 | Oui, avec le schéma en SQL versionné ([ADR 0006](adr/0006-schema-en-sql-versionne.md)) |
| Q5 | Hébergeur (UE) | Plus tard, avant la phase 7 |
| Q6 | Fournisseur d'e-mails | Plus tard, phase 6 |

## 11. Actions de ton côté (hors code)

- Créer le compte Salt Edge (offre Basic gratuite) et **vérifier que ton compte Revolut se connecte**.
- Demander à Salt Edge s'il signe avec une micro-entreprise, le prix au-delà de 100 connexions, et le contrat de traitement des données (DPA).
