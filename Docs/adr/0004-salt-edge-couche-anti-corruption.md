# ADR 0004 — Salt Edge isolé derrière une couche anti-corruption

- Statut : acceptée, 11/12/2026

## Contexte

Salt Edge (API v6) fournit uniquement les comptes et les paiements. Toute l'analyse est faite par l'application. Le fournisseur pourrait changer un jour (prix, couverture, conditions pour une micro-entreprise).

## Décision

- Seul le module **Banking** parle à Salt Edge. Il traduit les objets Salt Edge en objets de notre domaine ; aucun type Salt Edge ne sort du module.
- Les autres modules reçoivent des événements neutres (« paiements importés », « connexion expirée »…). Changer de fournisseur ne toucherait que Banking.
- Client HTTP typé, avec reprises, disjoncteur et délais (Microsoft.Extensions.Http.Resilience). Les erreurs Salt Edge sont traduites en résultats métier, jamais propagées telles quelles.
- **Callbacks** Salt Edge : authenticité vérifiée, message durable déposé dans Wolverine, réponse rapide, traitement en arrière-plan, idempotent. Le callback n'est qu'un signal : l'état de la connexion est relu par un appel authentifié à Salt Edge.
- **Actualisation automatique** activée à la création de chaque connexion (elle est désactivée par défaut côté Salt Edge), plus une lecture quotidienne des nouveaux paiements par l'application (RG-SYN-02).
- Aucune donnée personnelle envoyée à Salt Edge : le client Salt Edge est identifié par un identifiant interne opaque (RG-CNX-02).
- Seules les données listées par les règles de gestion sont gardées (RG-CNX-01, RG-SYN-04). La réponse brute de Salt Edge n'est pas conservée : elle contient des données inutiles et sensibles (soldes, IBAN des contreparties, identité du titulaire).
- Banking ne stocke pas les paiements : il les traduit et les publie, et c'est Ledger qui les enregistre (dédoublonnés par compte et identifiant Salt Edge, RG-SYN-05).
- Les tests utilisent un faux Salt Edge (WireMock.Net) alimenté par des réponses réelles enregistrées depuis le bac à sable.

## Alternatives écartées

- **Appeler Salt Edge depuis chaque module** : dépendance diffuse, changement de fournisseur impossible.
- **Client généré depuis le fichier OpenAPI de Salt Edge** : possible, mais il exposerait des centaines de types dont nous n'utilisons qu'une petite partie. Un client écrit à la main sur les quelques appels utiles reste plus lisible et plus testable.

## Conséquences

- Un travail de traduction à maintenir quand Salt Edge fait évoluer son API.
- La conversion des montants (flottant vers décimal exact) est un point critique, couvert par des tests dédiés.
