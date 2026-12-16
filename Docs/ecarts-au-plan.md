# Écarts au plan d'attaque du backend

Ce que le backend livré fait autrement que le [plan](plan-d-attaque-backend.md) validé le 11/12/2026, avec la
raison de chaque écart et ce qu'il reste à faire.

## 1. Outils remplacés

| Prévu au plan | Livré | Raison | Reste à faire |
|---|---|---|---|
| Testcontainers (PostgreSQL 18 et Keycloak dans des conteneurs) | Base PostgreSQL 18 locale, neuve et jetable à chaque exécution (`walletflow_it_…`), migrée par l'outil de production | Docker n'est pas installé sur le poste | Rien pour PostgreSQL : la CI utilise un service `postgres:18` |
| Tests d'intégration avec un vrai Keycloak (phase 2) | L'inscription, la connexion et la suppression d'un compte passent par un vrai Keycloak et l'API réelle, sur le poste (`keycloak/tester-comptes.sh`) et dans le job `comptes` de la CI. Les autres tests gardent des jetons signés au format de Keycloak par une clé de test (`EmetteurJetons`) et un faux client d'administration | Ces tests règlent les revendications du jeton une à une et tournent sans Keycloak | Rien |
| Aspire AppHost (tout lancer d'un clic) | `database/dev/preparer-base-locale.sh` et `keycloak/demarrer-keycloak-local.sh` (Keycloak 26.8.2 par Java, sans Docker) | L'AppHost lance PostgreSQL et Keycloak dans des conteneurs | Créer l'AppHost une fois Docker installé. `ServiceDefaults` (télémétrie, santé, résilience) est déjà en place |
| Faux Salt Edge WireMock.Net nourri de réponses réelles du bac à sable | `FauxSaltEdge` : faux fournisseur en mémoire, avec état (clients, connexions, consentements, transactions, callbacks signés RSA) | Le compte Salt Edge n'existe pas encore : aucune réponse réelle à enregistrer. Les scénarios ont besoin d'un état | Enregistrer des réponses du bac à sable dès que le compte existe et vérifier le client contre elles |
| Stryker.NET (mutations, seuil en CI, passage nocturne) | Campagnes de mutations ciblées par script : mutant appliqué, tests du module lancés, fichier restauré | Choix de cibler les règles à risque (verrous, filtres, conditions métier) plutôt qu'un balayage complet | Ajouter Stryker la nuit en CI avec un seuil |
| Scan de l'image par Trivy en CI | Programme officiel téléchargé et contrôlé par son empreinte dans le job `image`, sans l'action GitHub de Trivy | Des versions de Trivy et de son action ont été piratées en mars 2026 ; l'action en appelle une autre et lui transmet le jeton du dépôt | Changer la version et l'empreinte à la main dans `ci.yml` : Dependabot ne les suit pas |
| Instantané du contrat OpenAPI avec Verify | Test maison : le document est comparé à `tests/…/Contrat/openapi-v1.json`, l'écart est écrit à côté (`openapi-v1.recu.json`) | Même résultat sans dépendance de plus | Rien |
| Asp.Versioning | Préfixe `/v1` dans les routes | Une seule version pour l'instant ; le paquet n'apporte rien tant qu'il n'y a pas de v2 | L'ajouter avec la v2 |
| Lanceur de migrations (DbUp, Grate…) | Lanceur maison `WalletFlow.Database` (ADR 0006) | Une transaction et une empreinte par script suffisent ; le paquet `dbup-postgresql`, déclaré sans usage, a été retiré | Rien |
| Masquage automatique des journaux (Microsoft.Extensions.Compliance.Redaction) | Messages de journal générés à la compilation (`LoggerMessage`), qui ne prennent que des identifiants internes et des codes ; paquet retiré | Le paquet était référencé sans être configuré : il ne masquait rien. Aucune donnée personnelle n'est passée aux journaux | L'ajouter, avec la classification des données, le jour où un journal doit porter une donnée personnelle |
| HybridCache | Aucun cache | Aucune requête mesurée ne le justifie (voir le [rapport d'attaque](rapport-attaque.md), §8) | Rien |

## 2. Structure

| Prévu | Livré | Raison |
|---|---|---|
| Une commande ou une requête par fichier (ADR 0001) | Un fichier par ressource (`GestionCategories.cs`, `GestionPaiements.cs`…) qui réunit ses commandes, ses requêtes et leurs validations | Les cas d'une même ressource partagent leurs lectures, leurs règles et leurs codes d'erreur. ADR 0001 amendée |
| Scripts de migration jamais modifiés après application (ADR 0006) | Scripts 001 à 003 révisés sur place lors des corrections de l'audit (13/12/2026) | Aucune base de production n'existe encore ; la règle vaut dès le premier déploiement. ADR 0006 amendée |
| Chaque module a ses contrats (`*.Contracts`) | Notifications n'a pas de projet Contracts | Aucun autre module ne consomme Notifications. Le test d'architecture accepte ce cas pour ce seul module |
| Filtres globaux EF Core, et RLS « à valider » | Les deux, sur chaque table qui porte un utilisateur | Décision Q3. Chaque protection suffit seule à bloquer une fuite (vérifié par mutation, voir le rapport d'attaque, §1) |
| Chiffrement applicatif des champs sensibles (IBAN, identifiants Salt Edge) | Aucun IBAN stocké ; identifiants Salt Edge en clair, base chiffrée chez l'hébergeur | Minimisation (RG-CNX-01, RG-SYN-04) : un nom de compte qui ressemble à un IBAN est réduit à ses 4 derniers caractères. Les identifiants Salt Edge ne donnent accès à rien sans les clés de l'application |

## 3. Décisions encore ouvertes

| # | Question | État |
|---|---|---|
| Q5 | Hébergeur (UE) | Non choisi. [deploiement.md](deploiement.md) décrit ce que l'API attend de n'importe quel hébergeur |
| Q6 | Fournisseur d'e-mails | Non choisi. L'envoi passe par SMTP (MailKit 5.1.0), donc n'importe quel fournisseur convient : il doit signer le domaine (SPF, DKIM, DMARC) |
| — | Compte Salt Edge | À créer par toi (statut de micro-entrepreneur à faire confirmer par Salt Edge), avec le contrat et le DPA |
