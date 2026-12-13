-- Mesure des requêtes chaudes du Ledger et des abonnements sur un million de paiements (phase 7).
-- À lancer par mesurer.sh sur une base jetable déjà migrée, en superutilisateur : les requêtes mesurées
-- tournent sous le rôle walletflow_api, donc avec la RLS, comme dans l'application.
-- Chaque mesure recopie à la main le SQL qu'EF produit pour la méthode citée (Ledger.Infrastructure/Persistance/
-- Depots.cs), filtre « id_utilisateur = … » des filtres de requête EF compris : modifier l'une de ces méthodes
-- impose de reporter le changement ici, puis de relancer mesurer.sh.
\set ON_ERROR_STOP on
SET synchronous_commit = off;

-- 199 utilisateurs ordinaires à 4 500 paiements (25 mois d'historique) et un utilisateur extrême à 104 500.
CREATE TEMP TABLE essai_utilisateur AS
SELECT pg_catalog.uuidv7() AS id, pg_catalog.uuidv7() AS compte, n, CASE WHEN n = 1 THEN 104500 ELSE 4500 END AS volume
FROM pg_catalog.generate_series(1, 200) AS n;

CREATE TEMP TABLE essai_categorie AS
SELECT pg_catalog.row_number() OVER (ORDER BY id_categorie) - 1 AS rang, id_categorie
FROM ledger.categorie WHERE code_systeme IS NOT NULL;

INSERT INTO ledger.paiement (id_paiement, id_compte, id_utilisateur, id_categorie, identifiant_fournisseur, date_operation,
    montant, devise, libelle, cle_marchand, nom_marchand, statut, source_categorie, importe_le, modifie_le)
SELECT pg_catalog.uuidv7(), u.compte, u.id, c.id_categorie, 'p' || i, current_date - (i % 760),
    CASE WHEN i % 10 = 0 THEN (i % 3000)::numeric ELSE -((i % 9000)::numeric / 100 + 1) END,
    'EUR', 'CB MARCHAND ' || (i % 400), 'lib:MARCHAND ' || (i % 400), 'MARCHAND ' || (i % 400),
    CASE WHEN i % 200 = 0 THEN 'en_attente' ELSE 'comptabilise' END, 'defaut', now(), now()
FROM essai_utilisateur u
CROSS JOIN LATERAL pg_catalog.generate_series(1, u.volume) AS i
JOIN essai_categorie c ON c.rang = i % (SELECT count(*) FROM essai_categorie);

ANALYZE ledger.paiement;
SELECT count(*) AS paiements, pg_catalog.pg_size_pretty(pg_catalog.pg_total_relation_size('ledger.paiement')) AS taille FROM ledger.paiement;

-- Mesures pour l'utilisateur extrême, puis pour un utilisateur ordinaire.
SELECT id AS extreme FROM essai_utilisateur WHERE n = 1 \gset
SELECT compte AS compte_extreme FROM essai_utilisateur WHERE n = 1 \gset
SELECT id AS ordinaire FROM essai_utilisateur WHERE n = 2 \gset
GRANT SELECT ON essai_utilisateur, essai_categorie TO walletflow_api;

\echo '=== utilisateur extrême (104 500 paiements) ==='
BEGIN;
SELECT pg_catalog.set_config('app.utilisateur_id', :'extreme', true);
SET LOCAL ROLE walletflow_api;

-- RequetesLedger.PaiementsAsync, sans filtre.
\echo '--- 1. première page de la liste (50 + 1)'
EXPLAIN (ANALYZE, BUFFERS, COSTS OFF, TIMING ON)
SELECT * FROM ledger.paiement WHERE id_utilisateur = :'extreme'
ORDER BY date_operation DESC, id_paiement DESC LIMIT 51;

\echo '--- 2. page au milieu de l''historique, curseur non borné (ancienne requête)'
EXPLAIN (ANALYZE, BUFFERS, COSTS OFF, TIMING ON)
SELECT * FROM ledger.paiement WHERE id_utilisateur = :'extreme'
  AND (date_operation < current_date - 400 OR (date_operation = current_date - 400 AND id_paiement < 'ffffffff-ffff-7fff-bfff-ffffffffffff'))
ORDER BY date_operation DESC, id_paiement DESC LIMIT 51;

-- RequetesLedger.PaiementsAsync, avec curseur.
\echo '--- 2b. même page, curseur borné de l''application (date <= X ET (date < X OU id < Y))'
EXPLAIN (ANALYZE, BUFFERS, COSTS OFF, TIMING ON)
SELECT * FROM ledger.paiement WHERE id_utilisateur = :'extreme'
  AND date_operation <= current_date - 400
  AND (date_operation < current_date - 400 OR id_paiement < 'ffffffff-ffff-7fff-bfff-ffffffffffff')
ORDER BY date_operation DESC, id_paiement DESC LIMIT 51;

-- RequetesLedger.PaiementsAsync, filtrée sur des catégories.
\echo '--- 3. liste filtrée sur une catégorie'
EXPLAIN (ANALYZE, BUFFERS, COSTS OFF, TIMING ON)
SELECT * FROM ledger.paiement WHERE id_utilisateur = :'extreme'
  AND id_categorie = ANY (ARRAY(SELECT id_categorie FROM essai_categorie WHERE rang IN (3, 4)))
ORDER BY date_operation DESC, id_paiement DESC LIMIT 51;

-- RequetesLedger.SommesParCategorieAsync.
\echo '--- 4. répartition d''un mois par catégorie'
EXPLAIN (ANALYZE, BUFFERS, COSTS OFF, TIMING ON)
SELECT id_categorie, sum(CASE WHEN montant < 0 THEN -montant ELSE 0 END), sum(CASE WHEN montant > 0 THEN montant ELSE 0 END),
       count(*), count(*) FILTER (WHERE statut = 'en_attente')
FROM ledger.paiement
WHERE id_utilisateur = :'extreme' AND date_operation >= date_trunc('month', current_date)::date
  AND date_operation <= (date_trunc('month', current_date) + interval '1 month - 1 day')::date AND devise = 'EUR'
GROUP BY id_categorie;

-- RequetesLedger.SommesParMoisAsync.
\echo '--- 5. évolution sur 12 mois de deux catégories'
EXPLAIN (ANALYZE, BUFFERS, COSTS OFF, TIMING ON)
SELECT date_part('year', date_operation), date_part('month', date_operation), sum(CASE WHEN montant < 0 THEN -montant ELSE 0 END),
       sum(CASE WHEN montant > 0 THEN montant ELSE 0 END), count(*)
FROM ledger.paiement
WHERE id_utilisateur = :'extreme' AND date_operation >= current_date - 365 AND date_operation <= current_date AND devise = 'EUR'
  AND id_categorie = ANY (ARRAY(SELECT id_categorie FROM essai_categorie WHERE rang IN (3, 4)))
GROUP BY 1, 2;

-- RequetesLedger.LireAsync (historique des débits lu par Subscriptions).
\echo '--- 6. historique des débits de 50 marchands (détection des abonnements)'
EXPLAIN (ANALYZE, BUFFERS, COSTS OFF, TIMING ON)
SELECT * FROM ledger.paiement
WHERE id_utilisateur = :'extreme' AND statut = 'comptabilise' AND montant < 0 AND cle_marchand IS NOT NULL
  AND cle_marchand = ANY (ARRAY(SELECT 'lib:MARCHAND ' || g FROM pg_catalog.generate_series(1, 50) g))
  AND date_operation >= current_date - 760
ORDER BY date_operation, id_paiement;

-- DepotLedger.LirePaiementsAsync.
\echo '--- 7. paquet d''import : 500 identifiants du fournisseur'
EXPLAIN (ANALYZE, BUFFERS, COSTS OFF, TIMING ON)
SELECT * FROM ledger.paiement
WHERE id_utilisateur = :'extreme' AND id_compte = :'compte_extreme'
  AND identifiant_fournisseur = ANY (ARRAY(SELECT 'p' || g FROM pg_catalog.generate_series(50000, 50499) g));

-- DepotLedger.AppliquerRegleAsync.
\echo '--- 8. règle de classement appliquée à un marchand (annulée)'
SAVEPOINT regle;
EXPLAIN (ANALYZE, BUFFERS, COSTS OFF, TIMING ON)
UPDATE ledger.paiement SET id_categorie = (SELECT id_categorie FROM essai_categorie WHERE rang = 5), source_categorie = 'regle',
  modifie_le = pg_catalog.now()
WHERE id_utilisateur = :'extreme' AND cle_marchand = 'lib:MARCHAND 7' AND source_categorie <> 'manuelle';
ROLLBACK TO SAVEPOINT regle;

-- RequetesLedger.TousLesPaiementsAsync.
\echo '--- 9. export : tous les paiements de l''utilisateur'
EXPLAIN (ANALYZE, BUFFERS, COSTS OFF, TIMING ON)
SELECT * FROM ledger.paiement WHERE id_utilisateur = :'extreme' ORDER BY date_operation, id_paiement;
COMMIT;

\echo '=== utilisateur ordinaire (4 500 paiements) ==='
BEGIN;
SELECT pg_catalog.set_config('app.utilisateur_id', :'ordinaire', true);
SET LOCAL ROLE walletflow_api;

\echo '--- 1. première page de la liste'
EXPLAIN (ANALYZE, BUFFERS, COSTS OFF, TIMING ON)
SELECT * FROM ledger.paiement WHERE id_utilisateur = :'ordinaire'
ORDER BY date_operation DESC, id_paiement DESC LIMIT 51;

\echo '--- 4. répartition d''un mois'
EXPLAIN (ANALYZE, BUFFERS, COSTS OFF, TIMING ON)
SELECT id_categorie, sum(CASE WHEN montant < 0 THEN -montant ELSE 0 END), sum(CASE WHEN montant > 0 THEN montant ELSE 0 END),
       count(*), count(*) FILTER (WHERE statut = 'en_attente')
FROM ledger.paiement
WHERE id_utilisateur = :'ordinaire' AND date_operation >= date_trunc('month', current_date)::date
  AND date_operation <= (date_trunc('month', current_date) + interval '1 month - 1 day')::date AND devise = 'EUR'
GROUP BY id_categorie;

-- RequetesLedger.SommesParMoisAsync.
\echo '--- 5. évolution sur 12 mois de deux catégories'
EXPLAIN (ANALYZE, BUFFERS, COSTS OFF, TIMING ON)
SELECT date_part('year', date_operation), date_part('month', date_operation), sum(CASE WHEN montant < 0 THEN -montant ELSE 0 END),
       sum(CASE WHEN montant > 0 THEN montant ELSE 0 END), count(*)
FROM ledger.paiement
WHERE id_utilisateur = :'ordinaire' AND date_operation >= current_date - 365 AND date_operation <= current_date AND devise = 'EUR'
  AND id_categorie = ANY (ARRAY(SELECT id_categorie FROM essai_categorie WHERE rang IN (3, 4)))
GROUP BY 1, 2;

\echo '--- 6. historique des débits de 50 marchands'
EXPLAIN (ANALYZE, BUFFERS, COSTS OFF, TIMING ON)
SELECT * FROM ledger.paiement
WHERE id_utilisateur = :'ordinaire' AND statut = 'comptabilise' AND montant < 0 AND cle_marchand IS NOT NULL
  AND cle_marchand = ANY (ARRAY(SELECT 'lib:MARCHAND ' || g FROM pg_catalog.generate_series(1, 50) g))
  AND date_operation >= current_date - 760
ORDER BY date_operation, id_paiement;
COMMIT;
