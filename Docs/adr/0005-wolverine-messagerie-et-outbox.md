# ADR 0005 — Wolverine pour la messagerie interne, l'outbox et les tâches planifiées

- Statut : acceptée, 11/12/2026

## Contexte

Les modules communiquent par événements (ADR 0001). Un événement ne doit jamais être perdu ni envoyé pour des données qui n'ont pas été enregistrées. L'application a aussi des tâches planifiées : synchronisation quotidienne, rappels de consentement, purges.

## Décision

- **Wolverine** (WolverineFx, licence MIT, vérifiée le 11/12/2026 sur le dépôt JasperFx/wolverine) avec stockage PostgreSQL :
  - commandes et événements traités par des gestionnaires simples ;
  - **outbox transactionnelle** : l'événement est écrit dans la même transaction que les données ;
  - **inbox** : un message reçu deux fois n'est traité qu'une fois ;
  - reprises avec délai croissant, messages en échec mis de côté pour analyse ;
  - messages planifiés pour les tâches récurrentes.
- Les gestionnaires restent du code ordinaire, testable sans Wolverine.

## Alternatives écartées

- **MediatR + MassTransit + Hangfire** : trois bibliothèques à assembler. MediatR et MassTransit (v9) sont devenus payants en usage commercial.
- **Outbox et planificateur écrits à la main** : faisable, mais beaucoup de code délicat (concurrence, reprises, nettoyage) à écrire, tester et maintenir nous-mêmes.

## Conséquences

- Wolverine applique des conventions (découverte des gestionnaires). Elles sont limitées par configuration explicite, et les tests d'architecture vérifient où vivent les gestionnaires.
- Le module complémentaire payant de JasperFx (CritterWatch) n'est pas utilisé.
