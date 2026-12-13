# ADR 0006 — Méthode Merise et schéma de base en SQL versionné

- Statut : acceptée, 11/12/2026 ; amendée le 13/12/2026 (outil, emplacement du script 001, révision avant production)

## Contexte

Les règles de gestion sont la source de vérité. Le schéma doit porter des éléments qu'EF Core génère mal ou pas du tout : politiques Row Level Security, droits par rôle, contraintes `CHECK`, index partiels, schémas par module.

## Décision

- Chaîne de conception : **règles de gestion → MCD → MLD → MPD** (script SQL PostgreSQL), chaque élément rattaché à la règle qui le justifie.
- Le **script SQL versionné** est la référence du schéma. Les évolutions sont de nouveaux scripts numérotés, jamais des modifications d'un script déjà appliqué. Amendement du 13/12/2026 : avant la première mise en production, aucune base réelle n'existe, et les scripts 001 à 003 ont été révisés sur place lors des corrections de l'audit ; la règle vaut dès le premier déploiement.
- Un fichier de tests SQL, rejouable dans une transaction annulée, vérifie les contraintes, les droits et les politiques RLS du schéma.
- **EF Core se contente de lire et d'écrire** dans ce schéma : pas de migrations EF Core. Un test d'intégration vérifie que le modèle EF Core correspond au schéma réel.
- Les scripts sont appliqués par un lanceur maison (`src/Host/WalletFlow.Database`, commandes `appliquer` et `verifier`) : chaque script s'exécute et s'inscrit au journal `migration.journal` dans la même transaction, avec son empreinte SHA-256 ; un script modifié après son application est refusé. Aucune bibliothèque n'est nécessaire pour cela (DbUp et Grate ont été écartés).
- Le script 001 est le MPD lui-même, `Docs/merise/mpd.sql`, embarqué sous le nom `001_schema_initial.sql` : il n'existe qu'en un exemplaire, celui que relisent les tests SQL. Les scripts suivants vivent dans `database/migrations`.

## Alternatives écartées

- **Migrations EF Core générées** : pratiques, mais le SQL des politiques RLS, des droits et des contraintes y serait écrit à la main de toute façon, en mélangeant deux sources de vérité.

## Conséquences

- Chaque changement de schéma demande de mettre à jour le MPD, le script et ses tests.
- Le modèle EF Core doit rester aligné sur le schéma : c'est le rôle du test de correspondance.
