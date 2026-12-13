# ADR 0003 — Keycloak pour l'identité, l'API en serveur de ressources

- Statut : acceptée, 11/12/2026 ; amendée le 13/12/2026 (client de service, tests)

## Contexte

L'inscription, la connexion, le mot de passe oublié et la double authentification sont confiés à Keycloak (RG-USR-01). Coder soi-même l'authentification est risqué et sans valeur pour le produit.

## Décision

- Keycloak gère toute l'identité. L'API ne voit jamais de mot de passe.
- Le frontend utilisera le flux **Authorization Code + PKCE** (client public). L'API est un **serveur de ressources** : elle valide à chaque requête la signature, l'émetteur, l'audience et l'expiration du jeton JWT.
- L'utilisateur est identifié par la revendication `sub` du jeton. Le profil applicatif est créé à la première requête authentifiée (RG-USR-06), sans synchronisation entre Keycloak et notre base.
- La configuration du realm (clients, politique de mot de passe, blocage après échecs, e-mail vérifié obligatoire, acceptation des CGU, durée des jetons) est **versionnée en JSON** dans le dépôt, importée automatiquement en local, et importée puis relue par la CI (`keycloak/verifier-realm.sh`).
- L'API appelle l'API d'administration de Keycloak seulement pour supprimer un compte (RG-RGPD-02), avec un client de service qui n'a que le rôle `manage-users`. Amendement du 13/12/2026 : Keycloak n'offre pas de rôle limité à la suppression, et `manage-users` donne tous les droits sur les comptes du realm. En compensation, le secret de ce client ne quitte pas le gestionnaire de secrets, l'API ne s'en sert que pour la suppression, et chaque action d'administration est gardée 6 mois dans les événements de Keycloak.

## Alternatives écartées

- **Authentification maison** (ASP.NET Identity) : tout le poids de la sécurité des comptes repose sur nous.
- **Service d'identité hébergé payant** (Auth0, Entra…) : coût par utilisateur et dépendance, alors que Keycloak est libre et maîtrisé.

## Conséquences

- Keycloak est un service à héberger, sauvegarder et mettre à jour en production.
- Les tests d'intégration simulent Keycloak (jetons signés par une clé de test, faux client d'administration) ; la CI importe le realm versionné dans un vrai Keycloak et relit ses réglages de sécurité. Rejouer l'inscription, la connexion et la suppression dans ce Keycloak reste à faire (voir les [écarts au plan](../ecarts-au-plan.md)).
