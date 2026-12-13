# ADR 0002 — PostgreSQL 18, un schéma par module, Row Level Security

- Statut : acceptée, 11/12/2026

## Contexte

Données financières personnelles : l'exactitude des montants, l'intégrité et l'isolation entre utilisateurs priment. Le risque n° 1 est qu'un utilisateur voie les paiements d'un autre (RG-USR-08).

## Décision

- **PostgreSQL 18** pour les données de l'application.
- **Une seule base, un schéma par module** (`users`, `banking`, `ledger`, `subscriptions`, `notifications`), plus un schéma pour l'outbox. Aucune clé étrangère ni jointure entre schémas de modules différents.
- **Keycloak a sa propre base**, séparée.
- **Montants** en `numeric(19,4)` avec leur devise ISO 4217. Les montants reçus en nombre flottant de Salt Edge sont convertis une seule fois, à l'entrée, par une conversion testée.
- **Identifiants** UUID v7 générés par l'application.
- **Dates** : `date` pour la date d'opération d'un paiement (la banque ne donne pas d'heure fiable), `timestamptz` en UTC pour tout horodatage.
- **Isolation entre utilisateurs** en deux couches : filtres globaux EF Core sur l'identifiant de l'utilisateur, et **Row Level Security** PostgreSQL sur chaque table qui porte des données d'un utilisateur. L'application se connecte avec un rôle qui n'est pas propriétaire des tables et ne peut pas contourner la RLS.
- Le rôle de l'application n'a que les droits nécessaires (pas de création ni de suppression de tables).

## Alternatives écartées

- **Une base par module** : isolation plus forte mais plusieurs bases à sauvegarder et à opérer, sans gain réel pour un monolithe.
- **Base documentaire (MongoDB…)** : moins de garanties transactionnelles et de contraintes pour des données financières.
- **Filtres applicatifs seuls** : un oubli dans une requête suffit à exposer les données d'un autre utilisateur.

## Conséquences

- Chaque connexion à la base doit porter l'identifiant de l'utilisateur courant (paramètre de session lu par les politiques RLS), y compris dans les traitements en arrière-plan.
- Les traitements qui agissent pour tous les utilisateurs (synchronisation quotidienne, purges) passent utilisateur par utilisateur, ou par un rôle dédié limité à ces opérations.
