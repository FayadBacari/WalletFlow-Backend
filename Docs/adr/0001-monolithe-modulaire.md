# ADR 0001 — Monolithe modulaire en architecture hexagonale

- Statut : acceptée, 11/12/2026 ; amendée le 13/12/2026 (tranches verticales)

## Contexte

Un seul développeur, un seul produit, un trafic de départ modeste. Le produit doit être vendu : il doit rester maintenable et pouvoir grandir sans réécriture.

## Décision

- Un seul service ASP.NET Core (.NET 10), découpé en modules : Users, Banking, Ledger, Subscriptions, Notifications.
- Chaque module a quatre projets : `Domain`, `Application`, `Infrastructure`, `Contracts`. Les dépendances vont vers l'intérieur (`Infrastructure → Application → Domain`).
- Un module ne connaît des autres que leur projet `Contracts` (événements d'intégration, interfaces de lecture). Jamais leurs tables, jamais leurs classes internes.
- Patterns DDD tactiques (agrégats, objets valeur, événements de domaine) là où il y a des règles métier : Ledger et Subscriptions surtout.
- Cas d'usage écrits en tranches verticales, un fichier par ressource : `GestionCategories.cs` réunit les commandes et les requêtes des catégories, avec leurs validations et leurs gestionnaires. Amendement du 13/12/2026 : le plan prévoyait un fichier par commande ou par requête ; les cas d'une même ressource partagent leurs lectures, leurs règles et leurs codes d'erreur, et les séparer dispersait ce code. L'écart est noté dans les [écarts au plan](../ecarts-au-plan.md).
- Les règles ci-dessus sont vérifiées par des tests d'architecture (ArchUnitNET) qui font échouer la CI.

## Alternatives écartées

- **Microservices** : réseau, déploiements multiples, cohérence distribuée et coût d'exploitation, sans besoin de passage à l'échelle indépendant.
- **Monolithe en couches classiques** (un seul projet Domain, un seul Application…) : les frontières métier se diluent avec le temps, et rien n'empêche un module de lire les données d'un autre.

## Conséquences

- Plus de projets dans la solution (environ 20), compensé par une structure identique d'un module à l'autre.
- Un module peut être extrait en service plus tard : il ne communique déjà que par contrats et événements.
