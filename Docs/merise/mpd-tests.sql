-- Tests du MPD (mpd.sql) — PostgreSQL 18
-- Rejouables : tout se passe dans une transaction annulée à la fin, la base n'est jamais modifiée.
-- Lancement, avec un rôle superutilisateur (il faut pouvoir endosser les trois rôles) :
--   psql -v ON_ERROR_STOP=1 -d <base> -f mpd-tests.sql
-- Le premier test qui échoue arrête tout. À la fin, le nombre de tests réussis est vérifié.

BEGIN;

-- ---------------------------------------------------------------------------------------------------
-- Outils de test (créés dans la transaction, donc annulés avec elle)
-- ---------------------------------------------------------------------------------------------------
CREATE SCHEMA essai_mpd;
GRANT USAGE ON SCHEMA essai_mpd TO walletflow_api, walletflow_systeme, walletflow_proprietaire;

CREATE TABLE essai_mpd.resultat (numero int PRIMARY KEY, regle text NOT NULL, description text NOT NULL);
GRANT SELECT, INSERT ON essai_mpd.resultat TO walletflow_api, walletflow_systeme, walletflow_proprietaire;

-- Endosse un rôle et pose l'utilisateur courant, comme le fera l'application.
CREATE FUNCTION essai_mpd.devenir(role_vise text, sub text, id uuid) RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    PERFORM set_config('role', role_vise, true);
    PERFORM set_config('app.sub_keycloak', coalesce(sub, ''), true);
    PERFORM set_config('app.utilisateur_id', coalesce(id::text, ''), true);
END
$$;

CREATE FUNCTION essai_mpd.verifier(numero int, regle text, condition boolean, description text)
    RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    IF condition IS NOT TRUE THEN
        RAISE EXCEPTION 'ÉCHEC T% (%) : %', numero, regle, description;
    END IF;
    INSERT INTO essai_mpd.resultat VALUES (numero, regle, description);
END
$$;

CREATE FUNCTION essai_mpd.attendre_erreur(numero int, regle text, requete text, etat_attendu text, description text)
    RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    BEGIN
        EXECUTE requete;
    EXCEPTION WHEN OTHERS THEN
        IF SQLSTATE = etat_attendu THEN
            INSERT INTO essai_mpd.resultat VALUES (numero, regle, description);
            RETURN;
        END IF;
        RAISE EXCEPTION 'ÉCHEC T% (%) : état % au lieu de % — %', numero, regle, SQLSTATE, etat_attendu, SQLERRM;
    END;
    RAISE EXCEPTION 'ÉCHEC T% (%) : aucune erreur, % attendue — %', numero, regle, etat_attendu, description;
END
$$;

CREATE FUNCTION essai_mpd.lignes(requete text) RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE
    nombre bigint;
BEGIN
    EXECUTE requete;
    GET DIAGNOSTICS nombre = ROW_COUNT;
    RETURN nombre;
END
$$;

CREATE FUNCTION essai_mpd.categorie_systeme(code text) RETURNS uuid LANGUAGE sql AS $$
    SELECT id_categorie FROM ledger.categorie WHERE code_systeme = code
$$;

-- ---------------------------------------------------------------------------------------------------
-- Jeu de données (en superutilisateur, qui n'est pas soumis à la RLS)
-- A = 0…0a, B = 0…0b
-- ---------------------------------------------------------------------------------------------------
INSERT INTO users.utilisateur (id_utilisateur, sub_keycloak, email, alertes_email, cree_le, derniere_connexion_le)
VALUES ('00000000-0000-7000-8000-00000000000a', 'sub-a', 'a@exemple.fr', true, now(), now()),
       ('00000000-0000-7000-8000-00000000000b', 'sub-b', 'b@exemple.fr', true, now(), now());

INSERT INTO banking.client_bancaire VALUES
    ('00000000-0000-7000-8000-00000000000a', 'se-client-a', '00000000-0000-7000-8000-0000000000e1', now()),
    ('00000000-0000-7000-8000-00000000000b', 'se-client-b', '00000000-0000-7000-8000-0000000000e2', now());

INSERT INTO banking.connexion (id_connexion, id_utilisateur, identifiant_fournisseur, code_banque, nom_banque,
                               etat, fin_consentement, cree_le)
VALUES ('00000000-0000-7000-8000-0000000000c1', '00000000-0000-7000-8000-00000000000a', 'se-cnx-a1',
        'revolut_lt', 'Revolut', 'active', now() + interval '180 days', now()),
       ('00000000-0000-7000-8000-0000000000c2', '00000000-0000-7000-8000-00000000000b', 'se-cnx-b1',
        'revolut_lt', 'Revolut', 'active', now() + interval '180 days', now());

INSERT INTO banking.compte (id_compte, id_connexion, id_utilisateur, identifiant_fournisseur, nom, type, devise, cree_le)
VALUES ('00000000-0000-7000-8000-0000000000d1', '00000000-0000-7000-8000-0000000000c1',
        '00000000-0000-7000-8000-00000000000a', 'se-cpt-a1', 'Compte EUR', 'courant', 'EUR', now()),
       ('00000000-0000-7000-8000-0000000000d2', '00000000-0000-7000-8000-0000000000c2',
        '00000000-0000-7000-8000-00000000000b', 'se-cpt-b1', 'Compte EUR', 'courant', 'EUR', now());

INSERT INTO ledger.categorie (id_categorie, id_utilisateur, id_parent, code_systeme, nom, couleur, cree_le)
VALUES ('00000000-0000-7000-8000-0000000000f1', '00000000-0000-7000-8000-00000000000b', NULL, NULL,
        'Perso B', '#8E24AA', now());

INSERT INTO ledger.paiement (id_paiement, id_compte, id_utilisateur, id_categorie, identifiant_fournisseur,
                             date_operation, montant, devise, libelle, statut, source_categorie, importe_le, modifie_le)
SELECT uuidv7(), compte, utilisateur, essai_mpd.categorie_systeme('courses'), 'se-tx-' || compte || '-' || n,
       current_date - n, -10.50 * n, 'EUR', 'CARREFOUR ' || n, 'comptabilise', 'defaut', now(), now()
FROM (VALUES ('00000000-0000-7000-8000-0000000000d1'::uuid, '00000000-0000-7000-8000-00000000000a'::uuid, 3),
             ('00000000-0000-7000-8000-0000000000d2'::uuid, '00000000-0000-7000-8000-00000000000b'::uuid, 2))
     AS jeu (compte, utilisateur, nombre),
     generate_series(1, nombre) AS n;

INSERT INTO subscriptions.abonnement (id_abonnement, id_utilisateur, cle_marchand, nom, periodicite, devise,
                                      montant_actuel, dernier_paiement_le, prochain_paiement_le, decision,
                                      activite, detecte_le)
VALUES ('00000000-0000-7000-8000-0000000000a1', '00000000-0000-7000-8000-00000000000a', 'netflix', 'Netflix',
        'mensuelle', 'EUR', 13.49, current_date, current_date + 30, 'a_confirmer', 'actif', now()),
       ('00000000-0000-7000-8000-0000000000a2', '00000000-0000-7000-8000-00000000000b', 'spotify', 'Spotify',
        'mensuelle', 'EUR', 11.12, current_date, current_date + 30, 'confirme', 'actif', now());

INSERT INTO notifications.alerte (id_alerte, id_utilisateur, id_connexion, type, cle_evenement, nom_sujet, cree_le)
VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000b', '00000000-0000-7000-8000-0000000000c2',
        'connexion_en_erreur', 'erreur:c2:1', 'Revolut', now());

-- ---------------------------------------------------------------------------------------------------
-- Structure et rôles
-- ---------------------------------------------------------------------------------------------------
SELECT essai_mpd.verifier(1, 'RG-CAT-01',
    (SELECT count(*) FROM ledger.categorie WHERE id_utilisateur IS NULL) = 19
    AND (SELECT count(*) FROM ledger.categorie
         WHERE code_systeme IN ('a_classer', 'revenus', 'virements_internes', 'loyer', 'courses', 'epargne')) = 6,
    '19 catégories système, dont À classer, Revenus, Virements internes, Loyer, Courses, Épargne');

SELECT essai_mpd.verifier(2, 'ADR 0002',
    NOT EXISTS (
        SELECT FROM pg_class AS c JOIN pg_namespace AS n ON n.oid = c.relnamespace
        WHERE n.nspname IN ('users', 'banking', 'ledger', 'subscriptions', 'notifications')
          AND c.relkind = 'r'
          AND (NOT c.relrowsecurity OR NOT c.relforcerowsecurity
               OR NOT EXISTS (SELECT FROM pg_policy AS p WHERE p.polrelid = c.oid)
               OR c.relowner <> 'walletflow_proprietaire'::regrole
               OR EXISTS (SELECT FROM aclexplode(coalesce(c.relacl, acldefault('r', c.relowner))) AS a
                          WHERE a.grantee = 0))),
    'chaque table : RLS activée et forcée, au moins une politique, propriétaire dédié, aucun droit à PUBLIC');

SELECT essai_mpd.verifier(3, 'ADR 0002',
    (SELECT count(*) FROM pg_roles
     WHERE rolname IN ('walletflow_api', 'walletflow_systeme', 'walletflow_proprietaire')
       AND NOT rolsuper AND NOT rolbypassrls AND NOT rolcreaterole AND NOT rolcreatedb AND NOT rolreplication) = 3
    AND NOT pg_has_role('walletflow_api', 'walletflow_proprietaire', 'MEMBER')
    AND NOT pg_has_role('walletflow_api', 'walletflow_systeme', 'MEMBER')
    AND NOT pg_has_role('walletflow_systeme', 'walletflow_proprietaire', 'MEMBER')
    AND NOT pg_has_role('walletflow_systeme', 'walletflow_api', 'MEMBER'),
    'rôles : aucun attribut de superutilisateur (pas de BYPASSRLS), api et systeme membres d''aucun autre rôle');

-- ---------------------------------------------------------------------------------------------------
-- Isolation entre utilisateurs (RG-USR-08)
-- ---------------------------------------------------------------------------------------------------
SELECT essai_mpd.devenir('walletflow_api', NULL, NULL);

SELECT essai_mpd.verifier(4, 'RG-USR-08',
    (SELECT count(*) FROM ledger.paiement) = 0 AND (SELECT count(*) FROM users.utilisateur) = 0
    AND (SELECT count(*) FROM notifications.alerte) = 0 AND (SELECT count(*) FROM banking.connexion) = 0,
    'sans utilisateur courant, aucune donnée visible');

SELECT set_config('app.utilisateur_id', '', true);
SELECT essai_mpd.verifier(5, 'RG-USR-08', (SELECT count(*) FROM ledger.paiement) = 0,
    'utilisateur courant vide (fin de SET LOCAL) : aucune ligne, sans erreur');

SELECT set_config('app.utilisateur_id', 'pas-un-uuid', true);
SELECT essai_mpd.attendre_erreur(6, 'RG-USR-08', 'SELECT count(*) FROM ledger.paiement', '22P02',
    'utilisateur courant invalide : la requête échoue au lieu de tout montrer');

RESET ROLE;
SELECT essai_mpd.devenir('walletflow_api', 'sub-a', '00000000-0000-7000-8000-00000000000a');

SELECT essai_mpd.verifier(7, 'RG-USR-08',
    (SELECT count(*) FROM ledger.paiement) = 3
    AND (SELECT count(*) FROM ledger.paiement WHERE id_utilisateur <> '00000000-0000-7000-8000-00000000000a') = 0
    AND (SELECT count(*) FROM subscriptions.abonnement) = 1 AND (SELECT count(*) FROM notifications.alerte) = 0
    AND (SELECT count(*) FROM banking.compte) = 1
    AND (SELECT count(*) FROM ledger.categorie WHERE id_utilisateur IS NOT NULL) = 0
    AND (SELECT count(*) FROM banking.client_bancaire) = 1,
    'A ne voit que ses paiements, abonnements, comptes, et aucune alerte ni catégorie de B');

SELECT essai_mpd.verifier(8, 'RG-USR-08',
    essai_mpd.lignes($q$UPDATE ledger.paiement SET source_categorie = 'manuelle'
                       WHERE id_utilisateur = '00000000-0000-7000-8000-00000000000b'$q$) = 0
    AND essai_mpd.lignes($q$DELETE FROM notifications.alerte
                           WHERE id_utilisateur = '00000000-0000-7000-8000-00000000000b'$q$) = 0
    AND essai_mpd.lignes($q$DELETE FROM subscriptions.abonnement
                           WHERE id_abonnement = '00000000-0000-7000-8000-0000000000a2'$q$) = 0,
    'A ne peut ni modifier ni supprimer les données de B (0 ligne touchée)');

SELECT essai_mpd.attendre_erreur(9, 'RG-USR-08',
    $q$INSERT INTO ledger.paiement (id_paiement, id_compte, id_utilisateur, id_categorie, identifiant_fournisseur,
         date_operation, montant, devise, libelle, statut, source_categorie, importe_le, modifie_le)
       VALUES (uuidv7(), '00000000-0000-7000-8000-0000000000d2', '00000000-0000-7000-8000-00000000000b',
         essai_mpd.categorie_systeme('courses'), 'se-tx-pirate', current_date, -1, 'EUR', 'X',
         'comptabilise', 'defaut', now(), now())$q$,
    '42501', 'A ne peut pas écrire une ligne au nom de B');

SELECT essai_mpd.verifier(10, 'RG-USR-06',
    (SELECT count(*) FROM users.utilisateur) = 1
    AND (SELECT sub_keycloak FROM users.utilisateur) = 'sub-a',
    'A retrouve son profil par son sub Keycloak, et seulement le sien');

SELECT essai_mpd.attendre_erreur(11, 'RG-USR-01',
    $q$UPDATE users.utilisateur SET sub_keycloak = 'sub-b'$q$, '42501',
    'le lien avec le compte Keycloak ne se modifie pas');

SELECT essai_mpd.attendre_erreur(12, 'RG-SYN-07',
    $q$UPDATE ledger.paiement SET identifiant_fournisseur = 'autre'$q$, '42501',
    'l''identifiant d''un paiement chez le fournisseur ne se modifie pas');

SELECT essai_mpd.attendre_erreur(13, 'RG-USR-08',
    $q$UPDATE ledger.paiement SET id_utilisateur = '00000000-0000-7000-8000-00000000000b'$q$, '42501',
    'un paiement ne change pas de propriétaire');

-- ---------------------------------------------------------------------------------------------------
-- Catégories (RG-CAT-*)
-- ---------------------------------------------------------------------------------------------------
SELECT essai_mpd.verifier(14, 'RG-CAT-02',
    essai_mpd.lignes($q$UPDATE ledger.categorie SET nom = 'Piraté' WHERE id_utilisateur IS NULL$q$) = 0
    AND essai_mpd.lignes($q$DELETE FROM ledger.categorie WHERE code_systeme = 'loyer'$q$) = 0
    AND (SELECT count(*) FROM ledger.categorie WHERE id_utilisateur IS NULL) = 19,
    'les catégories système sont visibles mais ni modifiables ni supprimables');

SELECT essai_mpd.attendre_erreur(15, 'RG-CAT-02',
    $q$INSERT INTO ledger.categorie VALUES (uuidv7(), NULL, NULL, 'pirate', 'Pirate', '#263238', now())$q$,
    '23514', 'l''application ne crée pas de catégorie système');

INSERT INTO ledger.categorie VALUES ('00000000-0000-7000-8000-000000000101', '00000000-0000-7000-8000-00000000000a',
    essai_mpd.categorie_systeme('loisirs'), NULL, 'Sport', '#E53935', now());

SELECT essai_mpd.attendre_erreur(16, 'RG-CAT-03',
    $q$INSERT INTO ledger.categorie VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a',
         '00000000-0000-7000-8000-000000000101', NULL, 'Tennis', '#E53935', now())$q$,
    '23514', 'pas de troisième niveau');

SELECT essai_mpd.attendre_erreur(17, 'RG-CAT-03',
    $q$INSERT INTO ledger.categorie VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a',
         essai_mpd.categorie_systeme('a_classer'), NULL, 'Plus tard', '#E53935', now())$q$,
    '23514', '« À classer » n''a pas de sous-catégorie');

SELECT essai_mpd.attendre_erreur(18, 'RG-USR-08',
    $q$INSERT INTO ledger.categorie VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a',
         '00000000-0000-7000-8000-0000000000f1', NULL, 'Chez B', '#E53935', now())$q$,
    '23514', 'A ne peut pas créer une sous-catégorie sous une catégorie de B');

SELECT essai_mpd.attendre_erreur(19, 'RG-CAT-04',
    $q$INSERT INTO ledger.categorie VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a',
         essai_mpd.categorie_systeme('loisirs'), NULL, 'SPÔRT', '#E53935', now())$q$,
    '23505', 'deux sœurs ne portent pas le même nom, sans tenir compte des majuscules ni des accents');

SELECT essai_mpd.verifier(20, 'RG-CAT-04',
    essai_mpd.lignes($q$INSERT INTO ledger.categorie VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a',
         essai_mpd.categorie_systeme('sante'), NULL, 'Sport', '#E53935', now())$q$) = 1
    AND essai_mpd.lignes($q$INSERT INTO ledger.categorie VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a',
         essai_mpd.categorie_systeme('loisirs'), NULL, 'Courses', '#E53935', now())$q$) = 1,
    'même nom sous un autre parent accepté ; sous-catégorie au nom d''une catégorie système acceptée');

SELECT essai_mpd.attendre_erreur(21, 'RG-CAT-04',
    $q$INSERT INTO ledger.categorie VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a', NULL, NULL,
         'COURSES', '#E53935', now())$q$,
    '23514', 'une catégorie de premier niveau ne prend pas le nom d''une catégorie système');

SELECT essai_mpd.attendre_erreur(22, 'RG-CAT-04',
    $q$INSERT INTO ledger.categorie VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a', NULL, NULL,
         repeat('x', 41), '#E53935', now())$q$,
    '22001', 'nom de 41 caractères refusé');

SELECT essai_mpd.attendre_erreur(23, 'RG-CAT-04',
    $q$INSERT INTO ledger.categorie VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a', NULL, NULL,
         ' Vacances', '#E53935', now())$q$,
    '23514', 'nom avec espace au début refusé');

SELECT essai_mpd.attendre_erreur(24, 'RG-CAT-04',
    $q$INSERT INTO ledger.categorie VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a', NULL, NULL,
         '   ', '#E53935', now())$q$,
    '23514', 'nom vide refusé');

SELECT essai_mpd.attendre_erreur(25, 'RG-CAT-04',
    $q$INSERT INTO ledger.categorie VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a', NULL, NULL,
         'Couleur', 'rouge', now())$q$,
    '23514', 'couleur hors format refusée');

INSERT INTO ledger.categorie VALUES ('00000000-0000-7000-8000-000000000102', '00000000-0000-7000-8000-00000000000a',
    NULL, NULL, 'Enfants', '#43A047', now());
INSERT INTO ledger.categorie VALUES ('00000000-0000-7000-8000-000000000103', '00000000-0000-7000-8000-00000000000a',
    '00000000-0000-7000-8000-000000000102', NULL, 'Crèche', '#43A047', now());

SELECT essai_mpd.attendre_erreur(26, 'RG-CAT-05',
    $q$UPDATE ledger.categorie SET id_parent = essai_mpd.categorie_systeme('loisirs')
       WHERE id_categorie = '00000000-0000-7000-8000-000000000102'$q$,
    '23514', 'une catégorie qui a des sous-catégories ne descend pas d''un niveau');

SELECT essai_mpd.verifier(27, 'RG-CAT-05',
    essai_mpd.lignes($q$UPDATE ledger.categorie SET id_parent = NULL
                       WHERE id_categorie = '00000000-0000-7000-8000-000000000103'$q$) = 1,
    'une sous-catégorie peut remonter au premier niveau');

UPDATE ledger.categorie SET id_parent = '00000000-0000-7000-8000-000000000102'
WHERE id_categorie = '00000000-0000-7000-8000-000000000103';

SELECT essai_mpd.attendre_erreur(28, 'RG-CAT-07',
    $q$DELETE FROM ledger.categorie WHERE id_categorie = '00000000-0000-7000-8000-000000000102'$q$,
    '23503', 'une catégorie qui a des sous-catégories ne se supprime pas');

UPDATE ledger.paiement SET id_categorie = '00000000-0000-7000-8000-000000000101', source_categorie = 'manuelle'
WHERE identifiant_fournisseur LIKE 'se-tx-%-1';

SELECT essai_mpd.attendre_erreur(29, 'RG-CAT-07',
    $q$DELETE FROM ledger.categorie WHERE id_categorie = '00000000-0000-7000-8000-000000000101'$q$,
    '23503', 'une catégorie qui a encore des paiements ne se supprime pas');

-- ---------------------------------------------------------------------------------------------------
-- Paiements (RG-SYN-*) et règles de classement (RG-CLA-*)
-- ---------------------------------------------------------------------------------------------------
SELECT essai_mpd.attendre_erreur(30, 'RG-USR-08',
    $q$UPDATE ledger.paiement SET id_categorie = '00000000-0000-7000-8000-0000000000f1'$q$,
    '23514', 'un paiement ne peut pas viser une catégorie de B');

SELECT essai_mpd.attendre_erreur(31, 'RG-SYN-05',
    $q$INSERT INTO ledger.paiement (id_paiement, id_compte, id_utilisateur, id_categorie, identifiant_fournisseur,
         date_operation, montant, devise, libelle, statut, source_categorie, importe_le, modifie_le)
       SELECT uuidv7(), id_compte, id_utilisateur, id_categorie, identifiant_fournisseur, date_operation, montant,
         devise, libelle, statut, source_categorie, importe_le, modifie_le
       FROM ledger.paiement LIMIT 1$q$,
    '23505', 'un même paiement n''est jamais importé deux fois');

SELECT essai_mpd.attendre_erreur(32, 'RG-SYN-04',
    $q$UPDATE ledger.paiement SET montant_origine = 15 WHERE identifiant_fournisseur LIKE 'se-tx-%-2'$q$,
    '23514', 'un montant d''origine va toujours avec sa devise');

SELECT essai_mpd.attendre_erreur(33, 'RG-SYN-04',
    $q$UPDATE ledger.paiement SET code_mcc = 'ABCD'$q$, '23514', 'code MCC de 4 chiffres seulement');

SELECT essai_mpd.attendre_erreur(34, 'RG-SYN-04',
    $q$UPDATE ledger.paiement SET statut = 'annule'$q$, '23514', 'statut en attente ou comptabilisé seulement');

SELECT essai_mpd.attendre_erreur(35, 'RG-SYN-04',
    $q$INSERT INTO ledger.paiement (id_paiement, id_compte, id_utilisateur, id_categorie, identifiant_fournisseur,
         date_operation, montant, devise, libelle, statut, source_categorie, importe_le, modifie_le)
       VALUES (uuidv7(), '00000000-0000-7000-8000-0000000000d1', '00000000-0000-7000-8000-00000000000a',
         essai_mpd.categorie_systeme('courses'), 'se-tx-devise', current_date, -1, 'eur', 'X',
         'comptabilise', 'defaut', now(), now())$q$,
    '23514', 'devise ISO 4217 en majuscules');

SELECT essai_mpd.attendre_erreur(36, 'RG-SYN-04',
    $q$UPDATE ledger.paiement SET modifie_le = importe_le - interval '1 second'$q$, '23514',
    'un paiement n''est pas modifié avant d''être importé');

INSERT INTO ledger.regle_classement VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a',
    essai_mpd.categorie_systeme('courses'), 'carrefour', 'Carrefour', now());

SELECT essai_mpd.attendre_erreur(37, 'RG-CLA-03',
    $q$INSERT INTO ledger.regle_classement VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a',
         essai_mpd.categorie_systeme('loisirs'), 'carrefour', 'Carrefour', now())$q$,
    '23505', 'une seule règle par marchand');

SELECT essai_mpd.attendre_erreur(38, 'RG-USR-08',
    $q$INSERT INTO ledger.regle_classement VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a',
         '00000000-0000-7000-8000-0000000000f1', 'auchan', 'Auchan', now())$q$,
    '23514', 'une règle ne peut pas viser une catégorie de B');

-- ---------------------------------------------------------------------------------------------------
-- Connexions et comptes (RG-CNX-*)
-- ---------------------------------------------------------------------------------------------------
SELECT essai_mpd.attendre_erreur(39, 'RG-CNX-05',
    $q$INSERT INTO banking.connexion (id_connexion, id_utilisateur, identifiant_fournisseur, code_banque,
         nom_banque, etat, fin_consentement, cree_le)
       VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a', 'se-cnx-a-bis', 'revolut_lt', 'Revolut',
         'active', now(), now())$q$,
    '23505', 'une seule connexion par banque');

INSERT INTO banking.connexion (id_connexion, id_utilisateur, identifiant_fournisseur, code_banque, nom_banque,
                               etat, fin_consentement, cree_le)
SELECT CASE n WHEN 5 THEN '00000000-0000-7000-8000-0000000000c5'::uuid ELSE uuidv7() END,
       '00000000-0000-7000-8000-00000000000a', 'se-cnx-a' || n, 'banque_' || n, 'Banque ' || n,
       'active', now() + interval '180 days', now()
FROM generate_series(2, 5) AS n;

SELECT essai_mpd.attendre_erreur(40, 'RG-CNX-03',
    $q$INSERT INTO banking.connexion (id_connexion, id_utilisateur, identifiant_fournisseur, code_banque,
         nom_banque, etat, fin_consentement, cree_le)
       VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a', 'se-cnx-a6', 'banque_6', 'Banque 6',
         'active', now(), now())$q$,
    '23514', '5 connexions bancaires au plus');

SELECT essai_mpd.attendre_erreur(41, 'RG-CNX-06',
    $q$UPDATE banking.connexion SET etat = 'supprimee'$q$, '23514',
    'état active, consentement expiré ou en erreur seulement');

INSERT INTO banking.compte (id_compte, id_connexion, id_utilisateur, identifiant_fournisseur, nom, type, devise, cree_le)
VALUES (uuidv7(), '00000000-0000-7000-8000-0000000000c5', '00000000-0000-7000-8000-00000000000a',
        'se-cpt-a5', 'Livret', 'epargne', 'EUR', now());

-- La suppression se fait dans une requête à part : une sous-requête de la même requête verrait encore
-- l'état d'avant (même instantané).
SELECT set_config('essai.lignes', essai_mpd.lignes(
    $q$DELETE FROM banking.connexion WHERE id_connexion = '00000000-0000-7000-8000-0000000000c5'$q$)::text, true);

SELECT essai_mpd.verifier(42, 'RG-CNX-09',
    current_setting('essai.lignes') = '1'
    AND (SELECT count(*) FROM banking.compte WHERE id_connexion = '00000000-0000-7000-8000-0000000000c5') = 0,
    'supprimer une connexion supprime ses comptes');

RESET ROLE;

SELECT essai_mpd.attendre_erreur(43, 'RG-USR-08',
    $q$INSERT INTO banking.compte (id_compte, id_connexion, id_utilisateur, identifiant_fournisseur, nom, type,
         devise, cree_le)
       VALUES (uuidv7(), '00000000-0000-7000-8000-0000000000c1', '00000000-0000-7000-8000-00000000000b',
         'se-cpt-x', 'Mélange', 'courant', 'EUR', now())$q$,
    '23503', 'un compte appartient forcément au propriétaire de sa connexion');

SELECT essai_mpd.attendre_erreur(44, 'RG-USR-08',
    $q$INSERT INTO subscriptions.prelevement VALUES (uuidv7(), '00000000-0000-7000-8000-0000000000a1',
         '00000000-0000-7000-8000-00000000000b', current_date, 13.49)$q$,
    '23503', 'un prélèvement appartient forcément au propriétaire de son abonnement');

-- ---------------------------------------------------------------------------------------------------
-- Abonnements (RG-ABO-*) et alertes (RG-ALE-*)
-- ---------------------------------------------------------------------------------------------------
SELECT essai_mpd.devenir('walletflow_api', 'sub-a', '00000000-0000-7000-8000-00000000000a');

INSERT INTO subscriptions.prelevement VALUES ('00000000-0000-7000-8000-000000000201',
    '00000000-0000-7000-8000-0000000000a1', '00000000-0000-7000-8000-00000000000a', current_date - 30, 13.49);

SELECT essai_mpd.attendre_erreur(45, 'RG-ABO-06',
    $q$INSERT INTO subscriptions.prelevement VALUES ('00000000-0000-7000-8000-000000000201',
         '00000000-0000-7000-8000-0000000000a1', '00000000-0000-7000-8000-00000000000a', current_date, 13.49)$q$,
    '23505', 'un paiement n''est rattaché qu''à un seul abonnement');

SELECT essai_mpd.attendre_erreur(46, 'RG-ABO-04',
    $q$INSERT INTO subscriptions.prelevement VALUES (uuidv7(), '00000000-0000-7000-8000-0000000000a1',
         '00000000-0000-7000-8000-00000000000a', current_date, 0)$q$,
    '23514', 'un prélèvement a un montant strictement positif');

SELECT essai_mpd.attendre_erreur(47, 'RG-ABO-04',
    $q$UPDATE subscriptions.abonnement SET prochain_paiement_le = dernier_paiement_le$q$, '23514',
    'le prochain paiement prévu suit le dernier');

SELECT essai_mpd.attendre_erreur(48, 'RG-ABO-05',
    $q$UPDATE subscriptions.abonnement SET decision = 'supprime'$q$, '23514',
    'décision à confirmer, confirmé ou ignoré seulement');

SELECT essai_mpd.attendre_erreur(49, 'RG-ABO-04',
    $q$UPDATE subscriptions.abonnement SET nom = 'Netflix '$q$, '23514', 'nom d''abonnement sans espace autour');

INSERT INTO notifications.alerte (id_alerte, id_utilisateur, id_abonnement, type, cle_evenement, nom_sujet,
                                  montant_precedent, montant, devise, date_evenement, cree_le)
VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a', '00000000-0000-7000-8000-0000000000a1', 'hausse_prix',
        'hausse:a1:201', 'Netflix', 13.49, 15.99, 'EUR', current_date, now());

SELECT essai_mpd.attendre_erreur(50, 'RG-ALE-06',
    $q$INSERT INTO notifications.alerte (id_alerte, id_utilisateur, id_abonnement, type, cle_evenement, nom_sujet,
         montant_precedent, montant, devise, date_evenement, cree_le)
       VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a', '00000000-0000-7000-8000-0000000000a1',
         'hausse_prix', 'hausse:a1:201', 'Netflix', 13.49, 15.99, 'EUR', current_date, now())$q$,
    '23505', 'un même événement ne produit qu''une alerte');

SELECT essai_mpd.attendre_erreur(51, 'RG-ALE-02',
    $q$INSERT INTO notifications.alerte (id_alerte, id_utilisateur, id_abonnement, type, cle_evenement, nom_sujet,
         montant_precedent, montant, devise, date_evenement, cree_le)
       VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a', '00000000-0000-7000-8000-0000000000a1',
         'hausse_prix', 'hausse:a1:202', 'Netflix', 15.99, 13.49, 'EUR', current_date, now())$q$,
    '23514', 'une « hausse » doit être une hausse');

SELECT essai_mpd.attendre_erreur(52, 'RG-ALE-02',
    $q$INSERT INTO notifications.alerte (id_alerte, id_utilisateur, id_abonnement, type, cle_evenement, nom_sujet,
         montant, devise, date_evenement, cree_le)
       VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a', '00000000-0000-7000-8000-0000000000a1',
         'hausse_prix', 'hausse:a1:203', 'Netflix', 15.99, 'EUR', current_date, now())$q$,
    '23514', 'une hausse donne l''ancien et le nouveau montant');

SELECT essai_mpd.attendre_erreur(53, 'RG-ALE-01',
    $q$INSERT INTO notifications.alerte (id_alerte, id_utilisateur, id_abonnement, type, cle_evenement, nom_sujet,
         montant_precedent, montant, devise, date_precedente, date_evenement, cree_le)
       VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a', '00000000-0000-7000-8000-0000000000a1',
         'doublon', 'doublon:a1:1', 'Netflix', 13.49, 13.49, 'EUR', current_date, current_date - 3, now())$q$,
    '23514', 'un doublon cite ses deux dates dans l''ordre');

SELECT essai_mpd.attendre_erreur(54, 'RG-ALE-05',
    $q$INSERT INTO notifications.alerte (id_alerte, id_utilisateur, id_abonnement, type, cle_evenement, nom_sujet,
         date_evenement, cree_le)
       VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a', '00000000-0000-7000-8000-0000000000a1',
         'consentement_expire', 'expire:x', 'Revolut', current_date, now())$q$,
    '23514', 'une alerte de consentement concerne une connexion, pas un abonnement');

SELECT essai_mpd.attendre_erreur(55, 'RG-ALE-07',
    $q$UPDATE notifications.alerte SET lue_le = cree_le - interval '1 minute'$q$, '23514',
    'une alerte n''est pas lue avant d''exister');

SELECT set_config('essai.lignes', essai_mpd.lignes(
    $q$DELETE FROM subscriptions.abonnement WHERE id_abonnement = '00000000-0000-7000-8000-0000000000a1'$q$)::text, true);

SELECT essai_mpd.verifier(56, 'RG-ABO-04',
    current_setting('essai.lignes') = '1'
    AND (SELECT count(*) FROM subscriptions.prelevement) = 0,
    'supprimer un abonnement supprime ses prélèvements');

SELECT essai_mpd.attendre_erreur(57, 'RG-USR-05',
    $q$UPDATE users.utilisateur SET version_cgu = '2026-12'$q$, '23514',
    'la version des CGU acceptée va toujours avec sa date');

-- ---------------------------------------------------------------------------------------------------
-- Limites (RG-CAT-06, RG-CLA-07)
-- ---------------------------------------------------------------------------------------------------
INSERT INTO ledger.categorie
SELECT uuidv7(), '00000000-0000-7000-8000-00000000000a', NULL, NULL, 'Catégorie ' || n, '#1E88E5', now()
FROM generate_series(1, 100 - (SELECT count(*) FROM ledger.categorie
                               WHERE id_utilisateur = '00000000-0000-7000-8000-00000000000a')) AS n;

SELECT essai_mpd.attendre_erreur(58, 'RG-CAT-06',
    $q$INSERT INTO ledger.categorie VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a', NULL, NULL,
         'Une de trop', '#1E88E5', now())$q$,
    '23514', '100 catégories au plus');

INSERT INTO ledger.regle_classement
SELECT uuidv7(), '00000000-0000-7000-8000-00000000000a', essai_mpd.categorie_systeme('shopping'), 'marchand-' || n,
       'Marchand ' || n, now()
FROM generate_series(1, 500 - (SELECT count(*) FROM ledger.regle_classement
                               WHERE id_utilisateur = '00000000-0000-7000-8000-00000000000a')) AS n;

SELECT essai_mpd.attendre_erreur(59, 'RG-CLA-07',
    $q$INSERT INTO ledger.regle_classement VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a',
         essai_mpd.categorie_systeme('shopping'), 'marchand-de-trop', 'Marchand de trop', now())$q$,
    '23514', '500 règles de classement au plus');

-- ---------------------------------------------------------------------------------------------------
-- Rôles systeme et propriétaire
-- ---------------------------------------------------------------------------------------------------
RESET ROLE;
SELECT essai_mpd.devenir('walletflow_systeme', NULL, NULL);

SELECT essai_mpd.verifier(60, 'ADR 0002',
    (SELECT count(*) FROM banking.connexion) = 5 AND (SELECT count(*) FROM users.utilisateur) = 2,
    'systeme voit les connexions et utilisateurs de tous, pour planifier (politiques explicites, sans BYPASSRLS)');

SELECT essai_mpd.attendre_erreur(61, 'ADR 0002', 'SELECT count(*) FROM ledger.paiement', '42501',
    'systeme ne lit pas les paiements');

SELECT essai_mpd.attendre_erreur(62, 'ADR 0002',
    $q$UPDATE users.utilisateur SET email = 'pirate@exemple.fr'$q$, '42501',
    'systeme ne modifie pas l''adresse e-mail');

RESET ROLE;
SELECT essai_mpd.devenir('walletflow_proprietaire', 'sub-a', '00000000-0000-7000-8000-00000000000a');

SELECT essai_mpd.verifier(63, 'ADR 0002',
    (SELECT count(*) FROM ledger.paiement) = 0 AND (SELECT count(*) FROM users.utilisateur) = 0,
    'le propriétaire des tables ne voit aucune donnée (RLS forcée, aucune politique pour lui)');

RESET ROLE;
SELECT essai_mpd.devenir('walletflow_api', 'sub-a', '00000000-0000-7000-8000-00000000000a');

SELECT essai_mpd.attendre_erreur(64, 'ADR 0002', 'CREATE TABLE ledger.intrus (x int)', '42501',
    'l''application ne crée pas de table');

SELECT essai_mpd.attendre_erreur(65, 'ADR 0002', 'DROP TABLE ledger.paiement', '42501',
    'l''application ne supprime pas de table');

-- ---------------------------------------------------------------------------------------------------
-- Traitements d'arrière-plan : seul l'identifiant interne de l'utilisateur est posé
-- ---------------------------------------------------------------------------------------------------
RESET ROLE;
SELECT essai_mpd.devenir('walletflow_api', NULL, '00000000-0000-7000-8000-00000000000a');

SELECT essai_mpd.verifier(66, 'RG-ALE-08',
    (SELECT count(*) FROM users.utilisateur) = 1
    AND (SELECT email FROM users.utilisateur) = 'a@exemple.fr',
    'un traitement au nom de A lit le profil de A (adresse d''envoi des alertes), et seulement lui');

SELECT essai_mpd.verifier(67, 'RG-USR-08',
    essai_mpd.lignes($q$UPDATE users.utilisateur SET alertes_email = false$q$) = 0,
    'sans le sub Keycloak, le profil ne se modifie pas');

SELECT essai_mpd.attendre_erreur(68, 'RG-USR-06',
    $q$INSERT INTO users.utilisateur (id_utilisateur, sub_keycloak, email, cree_le, derniere_connexion_le)
       VALUES ('00000000-0000-7000-8000-0000000000aa', 'sub-pirate', 'p@exemple.fr', now(), now())$q$,
    '42501', 'un profil ne se crée qu''avec le sub Keycloak du jeton');

RESET ROLE;
SELECT essai_mpd.devenir('walletflow_systeme', NULL, NULL);

SELECT essai_mpd.verifier(69, 'ADR 0004',
    (SELECT count(*) FROM banking.client_bancaire WHERE identifiant_fournisseur = 'se-client-b') = 1,
    'systeme retrouve le propriétaire d''un client Salt Edge, pour rattacher un callback');

SELECT essai_mpd.attendre_erreur(70, 'RG-CNX-02',
    'SELECT identifiant_externe FROM banking.client_bancaire', '42501',
    'systeme ne lit pas l''identifiant externe envoyé à Salt Edge');

-- ---------------------------------------------------------------------------------------------------
-- Corrections de l'audit (C1, m2, m3, m15, m22, m28, m30, i1, i38, i39)
-- ---------------------------------------------------------------------------------------------------
SELECT essai_mpd.verifier(71, 'RG-RGPD-04',
    essai_mpd.lignes($q$UPDATE users.utilisateur SET suppression_demandee_le = now()
                       WHERE id_utilisateur = '00000000-0000-7000-8000-00000000000a'
                         AND suppression_demandee_le IS NULL$q$) = 1,
    'systeme pose la marque de suppression d''un compte inactif, sans le sub Keycloak');

SELECT essai_mpd.attendre_erreur(72, 'ADR 0002', 'SELECT email FROM users.utilisateur', '42501',
    'systeme ne lit pas les adresses e-mail');

SELECT essai_mpd.attendre_erreur(73, 'ADR 0002', 'SELECT sub_keycloak FROM users.utilisateur', '42501',
    'systeme ne lit pas les identifiants Keycloak');

SELECT essai_mpd.attendre_erreur(74, 'ADR 0002', 'SELECT nom_sujet, montant FROM notifications.alerte', '42501',
    'systeme ne lit pas le contenu des alertes');

SELECT essai_mpd.attendre_erreur(75, 'ADR 0002', 'SELECT count(*) FROM banking.compte', '42501',
    'systeme ne lit pas les comptes bancaires');

SELECT essai_mpd.verifier(76, 'RG-ABO-07',
    (SELECT count(DISTINCT id_utilisateur) FROM subscriptions.abonnement WHERE activite = 'actif') = 1,
    'systeme retrouve les utilisateurs qui ont un abonnement actif (A n''en a plus, B en a un)');

SELECT essai_mpd.attendre_erreur(77, 'ADR 0002', 'SELECT nom, montant_actuel FROM subscriptions.abonnement', '42501',
    'systeme ne lit ni le nom ni le montant des abonnements');

SELECT essai_mpd.attendre_erreur(78, 'ADR 0002',
    $q$UPDATE users.utilisateur SET derniere_connexion_le = now()$q$, '42501',
    'systeme ne modifie pas la date de dernière connexion');

RESET ROLE;
SELECT essai_mpd.devenir('walletflow_api', 'sub-a', '00000000-0000-7000-8000-00000000000a');

-- A est à la limite de 100 catégories : quelques-unes sont libérées, pour que la limite ne masque pas les refus testés.
DELETE FROM ledger.categorie
WHERE id_utilisateur = '00000000-0000-7000-8000-00000000000a' AND nom COLLATE "C" LIKE 'Catégorie 1_';

SELECT essai_mpd.attendre_erreur(79, 'RG-CAT-04',
    $q$INSERT INTO ledger.categorie VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a', NULL, NULL,
         'Hors palette', '#123456', now())$q$,
    '23514', 'une couleur hors de la palette est refusée, même bien formée');

SELECT essai_mpd.verifier(80, 'RG-CAT-04',
    (SELECT count(*) FROM ledger.categorie WHERE id_utilisateur IS NULL) = 19
    AND (SELECT count(DISTINCT couleur) FROM ledger.categorie WHERE id_utilisateur IS NULL) = 19,
    'les catégories système ont chacune une couleur de la palette, toutes différentes');

SELECT essai_mpd.attendre_erreur(81, 'RG-CLA-01',
    $q$UPDATE ledger.paiement SET id_categorie = '00000000-0000-7000-8000-000000000103', source_categorie = 'defaut'
       WHERE identifiant_fournisseur LIKE 'se-tx-%-3'$q$,
    '23514', 'un paiement classé par défaut ne vise qu''une catégorie système');

-- A est aussi à la limite de 500 règles : une règle est libérée, pour que la limite ne masque pas le refus testé.
DELETE FROM ledger.regle_classement
WHERE id_utilisateur = '00000000-0000-7000-8000-00000000000a' AND cle_marchand = 'marchand-1';

SELECT essai_mpd.attendre_erreur(82, 'RG-CLA-06',
    $q$INSERT INTO ledger.regle_classement (id_regle, id_utilisateur, id_categorie, cle_marchand, cree_le)
       VALUES (uuidv7(), '00000000-0000-7000-8000-00000000000a', essai_mpd.categorie_systeme('loisirs'),
               'sans-nom', now())$q$,
    '23502', 'une règle garde le nom lisible de son marchand');

INSERT INTO ledger.choix_attente VALUES ('00000000-0000-7000-8000-000000000301',
    '00000000-0000-7000-8000-0000000000d1', '00000000-0000-7000-8000-00000000000a',
    '00000000-0000-7000-8000-000000000103', current_date, -42, 'EUR', 'lib:BOULANGERIE', now(), now());

SELECT essai_mpd.attendre_erreur(83, 'RG-USR-08',
    $q$INSERT INTO ledger.choix_attente VALUES (uuidv7(), '00000000-0000-7000-8000-0000000000d1',
         '00000000-0000-7000-8000-00000000000a', '00000000-0000-7000-8000-0000000000f1', current_date, -1, 'EUR',
         NULL, now(), now())$q$,
    '23514', 'un choix gardé ne vise pas une catégorie de B');

SELECT essai_mpd.attendre_erreur(84, 'RG-USR-08',
    $q$INSERT INTO ledger.choix_attente VALUES (uuidv7(), '00000000-0000-7000-8000-0000000000d2',
         '00000000-0000-7000-8000-00000000000b', essai_mpd.categorie_systeme('courses'), current_date, -1, 'EUR',
         NULL, now(), now())$q$,
    '42501', 'A ne garde pas de choix au nom de B');

SELECT set_config('essai.lignes', essai_mpd.lignes(
    $q$DELETE FROM ledger.categorie WHERE id_categorie = '00000000-0000-7000-8000-000000000103'$q$)::text, true);

SELECT essai_mpd.verifier(85, 'RG-SYN-06',
    current_setting('essai.lignes') = '1'
    AND (SELECT count(*) FROM ledger.choix_attente) = 0,
    'un choix gardé disparaît avec sa catégorie');

SELECT essai_mpd.verifier(86, 'RG-CNX-05',
    essai_mpd.lignes($q$UPDATE banking.connexion SET tentative_doublon_le = now()
                       WHERE id_connexion = '00000000-0000-7000-8000-0000000000c1'$q$) = 1,
    'la tentative de seconde connexion à la même banque est notée sur la connexion existante');

SELECT essai_mpd.verifier(87, 'ADR 0004',
    essai_mpd.lignes($q$UPDATE banking.connexion SET synchro_bail_jusqu_au = now() + interval '5 minutes',
                              synchro_redemandee = true
                       WHERE id_connexion = '00000000-0000-7000-8000-0000000000c1'$q$) = 1
    AND essai_mpd.lignes($q$UPDATE banking.compte SET attente_plus_ancienne = '42'
                           WHERE id_compte = '00000000-0000-7000-8000-0000000000d1'$q$) = 1,
    'l''application tient le bail de synchronisation et le plus ancien paiement en attente');

RESET ROLE;

DO $$
DECLARE
    nom_contrainte text;
BEGIN
    BEGIN
        PERFORM essai_mpd.devenir('walletflow_api', 'sub-a', '00000000-0000-7000-8000-00000000000a');
        INSERT INTO ledger.categorie VALUES (pg_catalog.uuidv7(), '00000000-0000-7000-8000-00000000000a',
            NULL, NULL, 'Courses', '#E53935', pg_catalog.now());
    EXCEPTION WHEN check_violation THEN
        GET STACKED DIAGNOSTICS nom_contrainte = CONSTRAINT_NAME;
    END;
    RESET ROLE;
    PERFORM essai_mpd.verifier(88, 'RG-CAT-04', nom_contrainte = 'categorie_nom_reserve',
        'un refus d''un déclencheur porte le nom de sa contrainte, que l''application traduit');
END
$$;

-- ---------------------------------------------------------------------------------------------------
-- Bilan : le nombre de tests réussis prouve que tout a tourné.
-- ---------------------------------------------------------------------------------------------------
RESET ROLE;

DO $$
DECLARE
    reussis int := (SELECT count(*) FROM essai_mpd.resultat);
BEGIN
    IF reussis <> 88 THEN
        RAISE EXCEPTION 'ÉCHEC : % tests réussis au lieu de 88', reussis;
    END IF;
    RAISE NOTICE 'MPD : % tests réussis sur 88', reussis;
END
$$;

SELECT numero, regle, description FROM essai_mpd.resultat ORDER BY numero;

ROLLBACK;
