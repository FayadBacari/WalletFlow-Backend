-- Tests du script de création de la base (database/001_create_walletflow_schema.sql).
-- Ils vérifient les contraintes, les déclencheurs, les suppressions en cascade et les droits du MPD.
-- Tout se passe dans une seule transaction, annulée à la fin : la base reste vide.
--
-- Lancement, depuis le dossier WalletFlow-Backend :
--   psql -h localhost -U walletflow_app -d walletflow -v ON_ERROR_STOP=1 -f database/tests/test_001_create_walletflow_schema.sql

\set QUIET on
\set VERBOSITY terse
BEGIN;


-- Outil des tests : exécute une instruction qui doit être refusée, puis vérifie que la base
-- l'a refusée avec le code d'erreur attendu (23514 : CHECK, 23505 : unicité,
-- P0001 : refus d'un déclencheur, 42501 : droit refusé à l'application).
-- L'instruction refusée ne laisse aucune trace.
CREATE FUNCTION pg_temp.verifier_que_la_base_refuse_cette_instruction(
    instruction_sql_qui_doit_etre_refusee text,
    code_d_erreur_attendu_par_ce_test text,
    regle_verifiee_par_cette_instruction text)
RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    BEGIN
        EXECUTE instruction_sql_qui_doit_etre_refusee;
    EXCEPTION WHEN OTHERS THEN
        IF SQLSTATE = code_d_erreur_attendu_par_ce_test THEN
            RAISE NOTICE 'OK : %', regle_verifiee_par_cette_instruction;
            RETURN;
        END IF;
        RAISE EXCEPTION 'ÉCHEC : % (erreur % au lieu de %)',
            regle_verifiee_par_cette_instruction, SQLSTATE, code_d_erreur_attendu_par_ce_test;
    END;
    RAISE EXCEPTION 'ÉCHEC : % (la base a accepté l''instruction)', regle_verifiee_par_cette_instruction;
END;
$$;


-- Données communes aux tests de contraintes : un utilisateur, sa catégorie « Autres », un compte
-- avec une opération déjà reçue, un sac, et une suggestion acceptée qui a déjà créé son mouvement.
CREATE TEMP TABLE donnees_communes_aux_tests_de_contraintes (nom text PRIMARY KEY, identifiant uuid NOT NULL);

DO $$
DECLARE
    identifiant_de_l_utilisateur_des_contraintes uuid;
    identifiant_de_la_categorie_autres_commune uuid;
    identifiant_de_la_connexion_bancaire_commune uuid;
    identifiant_du_compte_bancaire_commun_aux_tests uuid;
    identifiant_du_sac_commun_aux_tests_contraintes uuid;
    identifiant_de_la_suggestion_commune_aux_tests uuid;
BEGIN
    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash)
    VALUES ('test-contraintes@exemple.test', 'empreinte-de-test')
    RETURNING id_utilisateur INTO identifiant_de_l_utilisateur_des_contraintes;

    INSERT INTO categorie (nom_categorie, est_categorie_autres, id_utilisateur)
    VALUES ('Autres', TRUE, identifiant_de_l_utilisateur_des_contraintes)
    RETURNING id_categorie INTO identifiant_de_la_categorie_autres_commune;

    INSERT INTO connexion_bancaire (id_connexion_externe, nom_banque, date_expiration_autorisation, id_utilisateur)
    VALUES ('connexion-contraintes', 'Banque de test', now() + interval '180 days', identifiant_de_l_utilisateur_des_contraintes)
    RETURNING id_connexion INTO identifiant_de_la_connexion_bancaire_commune;

    INSERT INTO compte_bancaire (id_compte_externe, nom_compte, solde_compte, date_solde, id_connexion)
    VALUES ('compte-contraintes', 'Compte courant', 150000, now(), identifiant_de_la_connexion_bancaire_commune)
    RETURNING id_compte INTO identifiant_du_compte_bancaire_commun_aux_tests;

    INSERT INTO transaction (id_transaction_externe, date_transaction, libelle_transaction,
                             montant_transaction, id_compte, id_categorie)
    VALUES ('operation-deja-recue', current_date, 'CARREFOUR', -4250,
            identifiant_du_compte_bancaire_commun_aux_tests, identifiant_de_la_categorie_autres_commune);

    INSERT INTO sac (nom_sac, id_utilisateur)
    VALUES ('Vacances', identifiant_de_l_utilisateur_des_contraintes)
    RETURNING id_sac INTO identifiant_du_sac_commun_aux_tests_contraintes;

    INSERT INTO suggestion (regle_suggestion, mois_suggestion, economie_mensuelle, statut_suggestion, date_statut_suggestion,
                            id_utilisateur)
    VALUES ('argent_disponible', DATE '2026-10-01', 3000, 'acceptee', now(), identifiant_de_l_utilisateur_des_contraintes)
    RETURNING id_suggestion INTO identifiant_de_la_suggestion_commune_aux_tests;

    INSERT INTO mouvement_sac (montant_mouvement, id_sac_arrivee, id_suggestion)
    VALUES (3000, identifiant_du_sac_commun_aux_tests_contraintes, identifiant_de_la_suggestion_commune_aux_tests);

    INSERT INTO donnees_communes_aux_tests_de_contraintes VALUES
        ('utilisateur', identifiant_de_l_utilisateur_des_contraintes),
        ('categorie_autres', identifiant_de_la_categorie_autres_commune),
        ('compte', identifiant_du_compte_bancaire_commun_aux_tests),
        ('sac', identifiant_du_sac_commun_aux_tests_contraintes),
        ('suggestion', identifiant_de_la_suggestion_commune_aux_tests);
END;
$$;


-- 1. Contraintes : chaque instruction ci-dessous enfreint une règle du MPD et doit être refusée.
DO $$
BEGIN
    -- Utilisateur (DD §3)
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash)
             VALUES ('Majuscules@Exemple.test', 'empreinte')$sql$,
        '23514', 'une adresse e-mail est enregistrée en minuscules');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash)
             VALUES ('test-contraintes@exemple.test', 'empreinte')$sql$,
        '23505', 'deux comptes ne partagent jamais la même adresse e-mail');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash, role_utilisateur)
             VALUES ('role@exemple.test', 'empreinte', 'administrateur')$sql$,
        '42501', 'l''application ne peut pas choisir le rôle d''un nouveau compte');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash, nb_blocages)
             VALUES ('blocages@exemple.test', 'empreinte', 9)$sql$,
        '23514', 'le nombre de blocages s''arrête à 8');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash, secret_totp_chiffre)
             VALUES ('totp@exemple.test', 'empreinte', 'secret-chiffre')$sql$,
        '23514', 'un secret TOTP n''existe que si la double authentification est activée');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash, double_auth_activee)
             VALUES ('totp-manquant@exemple.test', 'empreinte', TRUE)$sql$,
        '23514', 'la double authentification activée a toujours un secret TOTP');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash, nb_tentatives_echouees)
             VALUES ('tentatives@exemple.test', 'empreinte', 6)$sql$,
        '23514', 'il y a au plus 5 tentatives de connexion échouées');

    -- Liens envoyés par e-mail (DD §4.2)
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO jeton (type_jeton, empreinte_jeton, date_expiration_jeton, id_utilisateur)
             SELECT 'changement_email', repeat('b', 64), now(), identifiant
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur'$sql$,
        '23514', 'un lien de changement d''e-mail porte toujours la nouvelle adresse');

    -- Transactions et catégories (DD §5.3 et §6.1)
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO transaction (id_transaction_externe, date_transaction, libelle_transaction,
                                      montant_transaction, id_compte, id_categorie)
             SELECT 'operation-nulle', current_date, 'ESSAI', 0,
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'compte'),
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'categorie_autres')$sql$,
        '23514', 'une transaction n''a jamais un montant nul');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO transaction (id_transaction_externe, date_transaction, libelle_transaction,
                                      montant_transaction, id_compte, id_categorie)
             SELECT 'operation-ancienne', DATE '1999-12-31', 'ESSAI', -100,
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'compte'),
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'categorie_autres')$sql$,
        '23514', 'une transaction date au plus tôt du 01/01/2000');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO transaction (id_transaction_externe, date_transaction, libelle_transaction,
                                      montant_transaction, id_compte, id_categorie)
             SELECT 'operation-deja-recue', current_date, 'CARREFOUR', -4250,
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'compte'),
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'categorie_autres')$sql$,
        '23505', 'une opération reçue de la banque n''est enregistrée qu''une fois');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO categorie (nom_categorie, est_categorie_autres, id_utilisateur)
             SELECT 'Autres bis', TRUE, identifiant
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur'$sql$,
        '23505', 'un utilisateur n''a qu''une seule catégorie « Autres »');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO categorie (nom_categorie, id_utilisateur)
             SELECT 'AUTRES', identifiant
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur'$sql$,
        '23505', 'deux catégories d''un même utilisateur ne portent pas le même nom, majuscules ignorées');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO categorie (nom_categorie, id_utilisateur)
             SELECT noms.nom_choisi, identifiant
             FROM (VALUES ('Santé'), ('SANTÉ')) AS noms (nom_choisi)
             CROSS JOIN donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur'$sql$,
        '23505', 'une majuscule accentuée compte aussi comme la même lettre');

    -- Sacs, mouvements et suggestions (DD §7 et §8)
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO mouvement_sac (montant_mouvement) VALUES (100)$sql$,
        '23514', 'un mouvement a au moins un sac');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO mouvement_sac (montant_mouvement, id_sac_depart, id_sac_arrivee)
             SELECT 100, identifiant, identifiant
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'sac'$sql$,
        '23514', 'un mouvement relie deux sacs différents');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO mouvement_sac (montant_mouvement, id_sac_arrivee)
             SELECT 0, identifiant
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'sac'$sql$,
        '23514', 'un mouvement déplace un montant supérieur à 0');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO mouvement_sac (montant_mouvement, id_sac_arrivee, id_suggestion)
             SELECT 100,
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'sac'),
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'suggestion')$sql$,
        '23505', 'une suggestion acceptée crée au plus un mouvement');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO sac (nom_sac, date_objectif, id_utilisateur)
             SELECT 'Voyage', DATE '2030-01-01', identifiant
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur'$sql$,
        '23514', 'un sac n''a une date d''objectif que s''il a un montant à atteindre');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO suggestion (regle_suggestion, mois_suggestion, economie_mensuelle, id_utilisateur, id_categorie)
             SELECT 'argent_disponible', DATE '2026-09-01', 1000,
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur'),
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'categorie_autres')$sql$,
        '23514', 'seule la règle « dépassement de catégorie » vise une catégorie');

    -- Support et alertes (DD §9 et §10)
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_support (message_demande) VALUES ('Besoin d''aide')$sql$,
        '23514', 'une demande sans utilisateur a toujours une adresse de contact');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO parametrer (id_utilisateur, code_type_alerte, alerte_activee)
             SELECT identifiant, 'nouvel_appareil', FALSE
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur'$sql$,
        'P0001', 'une alerte de sécurité ne peut pas être désactivée');
END;
$$;


-- 2. GR Notif : une alerte désactivable peut être désactivée, mais une alerte de sécurité
--    ne peut pas l'être par une modification (tg_parametrer_controle).
DO $$
DECLARE
    identifiant_de_l_utilisateur_des_alertes uuid;
BEGIN
    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash)
    VALUES ('test-alertes@exemple.test', 'empreinte-de-test')
    RETURNING id_utilisateur INTO identifiant_de_l_utilisateur_des_alertes;

    INSERT INTO parametrer (id_utilisateur, code_type_alerte, alerte_activee)
    VALUES (identifiant_de_l_utilisateur_des_alertes, 'budget_atteint', FALSE),
           (identifiant_de_l_utilisateur_des_alertes, 'compte_bloque', TRUE);
    RAISE NOTICE 'OK : une alerte désactivable peut être désactivée';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format('UPDATE parametrer SET alerte_activee = FALSE WHERE id_utilisateur = %L AND code_type_alerte = %L',
               identifiant_de_l_utilisateur_des_alertes, 'compte_bloque'),
        'P0001', 'une alerte de sécurité ne peut pas non plus être désactivée par une modification');
END;
$$;


-- 3. GR Sacs : supprimer un sac remet son montant dans l'argent disponible, sans changer le solde
--    des autres sacs (tg_sac_avant_suppression et ON DELETE SET NULL). Si le déclencheur ne
--    supprimait pas les mouvements avec l'argent disponible, la suppression du sac échouerait.
DO $$
DECLARE
    identifiant_de_l_utilisateur_des_sacs uuid;
    identifiant_du_sac_que_le_test_supprime uuid;
    identifiant_du_sac_que_le_test_garde uuid;
    solde_du_sac_garde_avant_la_suppression bigint;
    solde_du_sac_garde_apres_la_suppression bigint;
    mouvements_restants_du_sac_garde_apres_suppression integer;
BEGIN
    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash)
    VALUES ('test-sacs@exemple.test', 'empreinte-de-test')
    RETURNING id_utilisateur INTO identifiant_de_l_utilisateur_des_sacs;

    INSERT INTO sac (nom_sac, id_utilisateur) VALUES ('Vacances', identifiant_de_l_utilisateur_des_sacs)
    RETURNING id_sac INTO identifiant_du_sac_que_le_test_supprime;
    INSERT INTO sac (nom_sac, id_utilisateur) VALUES ('Épargne', identifiant_de_l_utilisateur_des_sacs)
    RETURNING id_sac INTO identifiant_du_sac_que_le_test_garde;

    -- Argent disponible → Vacances (100), Vacances → argent disponible (30),
    -- Vacances → Épargne (20), Épargne → Vacances (10). Épargne vaut donc 20 − 10 = 10.
    INSERT INTO mouvement_sac (montant_mouvement, id_sac_depart, id_sac_arrivee) VALUES
        (100, NULL, identifiant_du_sac_que_le_test_supprime),
        (30, identifiant_du_sac_que_le_test_supprime, NULL),
        (20, identifiant_du_sac_que_le_test_supprime, identifiant_du_sac_que_le_test_garde),
        (10, identifiant_du_sac_que_le_test_garde, identifiant_du_sac_que_le_test_supprime);

    SELECT sum(CASE WHEN id_sac_arrivee = identifiant_du_sac_que_le_test_garde
                    THEN montant_mouvement ELSE -montant_mouvement END)
    INTO solde_du_sac_garde_avant_la_suppression
    FROM mouvement_sac
    WHERE identifiant_du_sac_que_le_test_garde IN (id_sac_depart, id_sac_arrivee);

    DELETE FROM sac WHERE id_sac = identifiant_du_sac_que_le_test_supprime;

    SELECT sum(CASE WHEN id_sac_arrivee = identifiant_du_sac_que_le_test_garde
                    THEN montant_mouvement ELSE -montant_mouvement END),
           count(*)
    INTO solde_du_sac_garde_apres_la_suppression, mouvements_restants_du_sac_garde_apres_suppression
    FROM mouvement_sac
    WHERE identifiant_du_sac_que_le_test_garde IN (id_sac_depart, id_sac_arrivee);

    ASSERT solde_du_sac_garde_avant_la_suppression = 10, 'Épargne devrait valoir 10 avant la suppression';
    ASSERT solde_du_sac_garde_apres_la_suppression = 10, 'Le solde d''Épargne a changé avec la suppression de Vacances';
    ASSERT mouvements_restants_du_sac_garde_apres_suppression = 2, 'Épargne devrait garder ses 2 mouvements';
    RAISE NOTICE 'OK : supprimer un sac garde le solde des autres sacs';
END;
$$;


-- 4. GR Comptes : déconnecter une banque supprime ses comptes et leurs transactions,
--    mais pas l'utilisateur (ON DELETE CASCADE).
DO $$
DECLARE
    identifiant_de_l_utilisateur_de_la_banque uuid;
    identifiant_de_la_categorie_autres_de_la_banque uuid;
    identifiant_de_la_connexion_que_le_test_supprime uuid;
    identifiant_du_compte_courant_de_la_connexion uuid;
    identifiant_du_livret_de_la_meme_connexion uuid;
    comptes_et_transactions_restants_apres_deconnexion integer;
BEGIN
    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash)
    VALUES ('test-banque@exemple.test', 'empreinte-de-test')
    RETURNING id_utilisateur INTO identifiant_de_l_utilisateur_de_la_banque;

    INSERT INTO categorie (nom_categorie, est_categorie_autres, id_utilisateur)
    VALUES ('Autres', TRUE, identifiant_de_l_utilisateur_de_la_banque)
    RETURNING id_categorie INTO identifiant_de_la_categorie_autres_de_la_banque;

    INSERT INTO connexion_bancaire (id_connexion_externe, nom_banque, date_expiration_autorisation, id_utilisateur)
    VALUES ('connexion-banque', 'Banque de test', now() + interval '180 days', identifiant_de_l_utilisateur_de_la_banque)
    RETURNING id_connexion INTO identifiant_de_la_connexion_que_le_test_supprime;

    INSERT INTO compte_bancaire (id_compte_externe, nom_compte, solde_compte, date_solde, id_connexion)
    VALUES ('compte-courant', 'Compte courant', 120000, now(), identifiant_de_la_connexion_que_le_test_supprime)
    RETURNING id_compte INTO identifiant_du_compte_courant_de_la_connexion;
    INSERT INTO compte_bancaire (id_compte_externe, nom_compte, solde_compte, date_solde, id_connexion)
    VALUES ('livret', 'Livret', 500000, now(), identifiant_de_la_connexion_que_le_test_supprime)
    RETURNING id_compte INTO identifiant_du_livret_de_la_meme_connexion;

    INSERT INTO transaction (id_transaction_externe, date_transaction, libelle_transaction,
                             montant_transaction, id_compte, id_categorie) VALUES
        ('operation-1', current_date, 'LOYER', -65000,
         identifiant_du_compte_courant_de_la_connexion, identifiant_de_la_categorie_autres_de_la_banque),
        ('operation-2', current_date, 'VIREMENT', 10000,
         identifiant_du_livret_de_la_meme_connexion, identifiant_de_la_categorie_autres_de_la_banque);

    DELETE FROM connexion_bancaire WHERE id_connexion = identifiant_de_la_connexion_que_le_test_supprime;

    SELECT (SELECT count(*) FROM compte_bancaire WHERE id_connexion = identifiant_de_la_connexion_que_le_test_supprime)
         + (SELECT count(*) FROM transaction
            WHERE id_compte IN (identifiant_du_compte_courant_de_la_connexion, identifiant_du_livret_de_la_meme_connexion))
    INTO comptes_et_transactions_restants_apres_deconnexion;

    ASSERT comptes_et_transactions_restants_apres_deconnexion = 0,
        'Des comptes ou des transactions restent après la déconnexion de la banque';
    ASSERT EXISTS (SELECT 1 FROM utilisateur WHERE id_utilisateur = identifiant_de_l_utilisateur_de_la_banque),
        'L''utilisateur a disparu avec sa banque';
    RAISE NOTICE 'OK : déconnecter une banque supprime ses comptes et leurs transactions, pas l''utilisateur';
END;
$$;


-- 5. GR Dépenses : une catégorie ne disparaît qu'après le déplacement de ses transactions dans
--    « Autres » (clé différée). Elle emporte alors ses règles, et la suggestion qui la visait
--    reste, sans catégorie (ON DELETE CASCADE et SET NULL).
DO $$
DECLARE
    identifiant_de_l_utilisateur_des_categories uuid;
    identifiant_de_la_categorie_autres_du_test uuid;
    identifiant_de_la_categorie_loisirs_supprimee uuid;
    identifiant_de_la_connexion_des_categories uuid;
    identifiant_du_compte_des_categories_testees uuid;
    identifiant_de_la_suggestion_sur_les_loisirs uuid;
    la_suppression_a_ete_refusee_par_la_base boolean := FALSE;
BEGIN
    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash)
    VALUES ('test-categories@exemple.test', 'empreinte-de-test')
    RETURNING id_utilisateur INTO identifiant_de_l_utilisateur_des_categories;

    INSERT INTO categorie (nom_categorie, est_categorie_autres, id_utilisateur)
    VALUES ('Autres', TRUE, identifiant_de_l_utilisateur_des_categories)
    RETURNING id_categorie INTO identifiant_de_la_categorie_autres_du_test;
    INSERT INTO categorie (nom_categorie, id_utilisateur)
    VALUES ('Loisirs', identifiant_de_l_utilisateur_des_categories)
    RETURNING id_categorie INTO identifiant_de_la_categorie_loisirs_supprimee;

    -- « Autres » existe aussi pour l'utilisateur des contraintes : deux utilisateurs peuvent porter le même nom.
    RAISE NOTICE 'OK : deux utilisateurs peuvent avoir une catégorie du même nom';

    -- Une catégorie peut changer les majuscules de son propre nom.
    UPDATE categorie SET nom_categorie = 'LOISIRS' WHERE id_categorie = identifiant_de_la_categorie_loisirs_supprimee;
    RAISE NOTICE 'OK : une catégorie peut changer les majuscules de son propre nom';

    INSERT INTO connexion_bancaire (id_connexion_externe, nom_banque, date_expiration_autorisation, id_utilisateur)
    VALUES ('connexion-categories', 'Banque de test', now() + interval '180 days', identifiant_de_l_utilisateur_des_categories)
    RETURNING id_connexion INTO identifiant_de_la_connexion_des_categories;
    INSERT INTO compte_bancaire (id_compte_externe, nom_compte, solde_compte, date_solde, id_connexion)
    VALUES ('compte-categories', 'Compte courant', 80000, now(), identifiant_de_la_connexion_des_categories)
    RETURNING id_compte INTO identifiant_du_compte_des_categories_testees;

    INSERT INTO transaction (id_transaction_externe, date_transaction, libelle_transaction,
                             montant_transaction, id_compte, id_categorie)
    VALUES ('operation-cinema', current_date, 'CINEMA', -1200,
            identifiant_du_compte_des_categories_testees, identifiant_de_la_categorie_loisirs_supprimee);
    INSERT INTO regle_classement (libelle_regle, id_categorie, id_utilisateur)
    VALUES ('CINEMA', identifiant_de_la_categorie_loisirs_supprimee, identifiant_de_l_utilisateur_des_categories);
    INSERT INTO suggestion (regle_suggestion, mois_suggestion, economie_mensuelle, id_utilisateur, id_categorie)
    VALUES ('depassement_categorie', DATE '2026-10-01', 1500, identifiant_de_l_utilisateur_des_categories,
            identifiant_de_la_categorie_loisirs_supprimee)
    RETURNING id_suggestion INTO identifiant_de_la_suggestion_sur_les_loisirs;

    -- Tant qu'une transaction est classée dans Loisirs, la catégorie ne peut pas disparaître.
    -- SET CONSTRAINTS ALL IMMEDIATE vérifie tout de suite la clé différée, au lieu d'attendre la fin.
    BEGIN
        DELETE FROM categorie WHERE id_categorie = identifiant_de_la_categorie_loisirs_supprimee;
        SET CONSTRAINTS ALL IMMEDIATE;
    EXCEPTION WHEN foreign_key_violation THEN
        la_suppression_a_ete_refusee_par_la_base := TRUE;
    END;
    SET CONSTRAINTS ALL DEFERRED;
    ASSERT la_suppression_a_ete_refusee_par_la_base, 'Une catégorie qui avait encore des transactions a été supprimée';
    RAISE NOTICE 'OK : une catégorie qui a encore des transactions ne peut pas être supprimée';

    -- Une fois ses transactions déplacées dans « Autres », elle disparaît.
    UPDATE transaction SET id_categorie = identifiant_de_la_categorie_autres_du_test
    WHERE id_categorie = identifiant_de_la_categorie_loisirs_supprimee;
    DELETE FROM categorie WHERE id_categorie = identifiant_de_la_categorie_loisirs_supprimee;
    SET CONSTRAINTS ALL IMMEDIATE;
    SET CONSTRAINTS ALL DEFERRED;

    ASSERT NOT EXISTS (SELECT 1 FROM regle_classement WHERE id_categorie = identifiant_de_la_categorie_loisirs_supprimee),
        'La règle de Loisirs n''a pas disparu avec sa catégorie';
    ASSERT (SELECT id_categorie FROM suggestion WHERE id_suggestion = identifiant_de_la_suggestion_sur_les_loisirs) IS NULL,
        'La suggestion vise encore la catégorie supprimée';
    ASSERT (SELECT count(*) FROM transaction
            WHERE id_compte = identifiant_du_compte_des_categories_testees
              AND id_categorie = identifiant_de_la_categorie_autres_du_test) = 1,
        'La transaction n''est pas dans « Autres »';
    RAISE NOTICE 'OK : après le déplacement de ses transactions, une catégorie disparaît avec ses règles';
END;
$$;


-- 6. GR Sacs : supprimer une suggestion garde le mouvement qu'elle a créé dans l'historique
--    du sac (ON DELETE SET NULL).
DO $$
DECLARE
    identifiant_de_l_utilisateur_des_suggestions uuid;
    identifiant_du_sac_qui_recoit_l_economie uuid;
    identifiant_de_la_suggestion_que_le_test_supprime uuid;
    identifiant_du_mouvement_cree_par_la_suggestion uuid;
BEGIN
    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash)
    VALUES ('test-suggestions@exemple.test', 'empreinte-de-test')
    RETURNING id_utilisateur INTO identifiant_de_l_utilisateur_des_suggestions;
    INSERT INTO sac (nom_sac, id_utilisateur) VALUES ('Épargne', identifiant_de_l_utilisateur_des_suggestions)
    RETURNING id_sac INTO identifiant_du_sac_qui_recoit_l_economie;
    INSERT INTO suggestion (regle_suggestion, mois_suggestion, economie_mensuelle, statut_suggestion, date_statut_suggestion,
                            id_utilisateur)
    VALUES ('epargne_insuffisante', DATE '2026-10-01', 2000, 'acceptee', now(), identifiant_de_l_utilisateur_des_suggestions)
    RETURNING id_suggestion INTO identifiant_de_la_suggestion_que_le_test_supprime;
    INSERT INTO mouvement_sac (montant_mouvement, id_sac_arrivee, id_suggestion)
    VALUES (2000, identifiant_du_sac_qui_recoit_l_economie, identifiant_de_la_suggestion_que_le_test_supprime)
    RETURNING id_mouvement INTO identifiant_du_mouvement_cree_par_la_suggestion;

    DELETE FROM suggestion WHERE id_suggestion = identifiant_de_la_suggestion_que_le_test_supprime;

    ASSERT EXISTS (SELECT 1 FROM mouvement_sac
                   WHERE id_mouvement = identifiant_du_mouvement_cree_par_la_suggestion AND id_suggestion IS NULL),
        'Le mouvement a disparu, ou vise encore la suggestion supprimée';
    RAISE NOTICE 'OK : supprimer une suggestion garde son mouvement dans l''historique du sac';
END;
$$;


-- 7. GR Admin : un visiteur peut écrire au support avec une adresse de contact, et les réponses
--    disparaissent avec leur demande (ON DELETE CASCADE).
DO $$
DECLARE
    identifiant_de_la_demande_que_le_test_supprime uuid;
BEGIN
    INSERT INTO demande_support (message_demande, email_contact)
    VALUES ('Mon compte est bloqué', 'visiteur@exemple.test')
    RETURNING id_demande INTO identifiant_de_la_demande_que_le_test_supprime;
    INSERT INTO reponse_support (contenu_reponse, id_demande) VALUES
        ('Voici comment le débloquer', identifiant_de_la_demande_que_le_test_supprime),
        ('Est-ce résolu ?', identifiant_de_la_demande_que_le_test_supprime);

    DELETE FROM demande_support WHERE id_demande = identifiant_de_la_demande_que_le_test_supprime;

    ASSERT NOT EXISTS (SELECT 1 FROM reponse_support WHERE id_demande = identifiant_de_la_demande_que_le_test_supprime),
        'Des réponses restent sans leur demande';
    RAISE NOTICE 'OK : un visiteur peut écrire au support, et les réponses disparaissent avec la demande';
END;
$$;


-- 8. GR Suppression et SS §7 : effacer un utilisateur efface toutes ses données. Ses événements
--    restent dans le journal, sans identifiant ni adresse IP (tg_utilisateur_avant_suppression).
DO $$
DECLARE
    identifiant_de_l_utilisateur_a_effacer uuid;
    identifiant_de_la_categorie_autres_effacee uuid;
    identifiant_de_la_connexion_bancaire_effacee uuid;
    identifiant_du_compte_bancaire_efface_avec_lui uuid;
    identifiant_du_premier_sac_de_l_utilisateur uuid;
    identifiant_du_second_sac_de_l_utilisateur uuid;
    identifiant_de_la_demande_de_l_utilisateur uuid;
    identifiants_des_evenements_du_journal_de_securite uuid[];
    nombre_de_mouvements_avant_les_insertions_du_test integer;
    nombre_de_lignes_restantes_apres_l_effacement integer;
BEGIN
    SELECT count(*) INTO nombre_de_mouvements_avant_les_insertions_du_test FROM mouvement_sac;

    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash, nom_utilisateur, prenom_utilisateur)
    VALUES ('test-effacement@exemple.test', 'empreinte-de-test', 'Martin', 'Alex')
    RETURNING id_utilisateur INTO identifiant_de_l_utilisateur_a_effacer;

    INSERT INTO categorie (nom_categorie, est_categorie_autres, id_utilisateur)
    VALUES ('Autres', TRUE, identifiant_de_l_utilisateur_a_effacer)
    RETURNING id_categorie INTO identifiant_de_la_categorie_autres_effacee;
    INSERT INTO regle_classement (libelle_regle, id_categorie, id_utilisateur)
    VALUES ('BOULANGERIE', identifiant_de_la_categorie_autres_effacee, identifiant_de_l_utilisateur_a_effacer);

    INSERT INTO connexion_bancaire (id_connexion_externe, nom_banque, date_expiration_autorisation, id_utilisateur)
    VALUES ('connexion-effacement', 'Banque de test', now() + interval '180 days', identifiant_de_l_utilisateur_a_effacer)
    RETURNING id_connexion INTO identifiant_de_la_connexion_bancaire_effacee;
    INSERT INTO compte_bancaire (id_compte_externe, nom_compte, solde_compte, date_solde, id_connexion)
    VALUES ('compte-effacement', 'Compte courant', 90000, now(), identifiant_de_la_connexion_bancaire_effacee)
    RETURNING id_compte INTO identifiant_du_compte_bancaire_efface_avec_lui;
    INSERT INTO transaction (id_transaction_externe, date_transaction, libelle_transaction,
                             montant_transaction, id_compte, id_categorie)
    VALUES ('operation-effacement', current_date, 'BOULANGERIE', -350,
            identifiant_du_compte_bancaire_efface_avec_lui, identifiant_de_la_categorie_autres_effacee);

    -- Deux sacs reliés par un mouvement : sans le déclencheur, effacer les sacs viderait les deux
    -- côtés de ce mouvement, ce que la contrainte « au moins un sac » refuse.
    INSERT INTO sac (nom_sac, id_utilisateur) VALUES ('Vacances', identifiant_de_l_utilisateur_a_effacer)
    RETURNING id_sac INTO identifiant_du_premier_sac_de_l_utilisateur;
    INSERT INTO sac (nom_sac, id_utilisateur) VALUES ('Épargne', identifiant_de_l_utilisateur_a_effacer)
    RETURNING id_sac INTO identifiant_du_second_sac_de_l_utilisateur;
    INSERT INTO mouvement_sac (montant_mouvement, id_sac_depart, id_sac_arrivee) VALUES
        (500, NULL, identifiant_du_premier_sac_de_l_utilisateur),
        (200, identifiant_du_premier_sac_de_l_utilisateur, identifiant_du_second_sac_de_l_utilisateur);

    INSERT INTO suggestion (regle_suggestion, mois_suggestion, economie_mensuelle, id_utilisateur)
    VALUES ('argent_disponible', DATE '2026-10-01', 3000, identifiant_de_l_utilisateur_a_effacer);
    INSERT INTO parametrer (id_utilisateur, code_type_alerte, alerte_activee)
    VALUES (identifiant_de_l_utilisateur_a_effacer, 'budget_atteint', FALSE);
    WITH alerte_envoyee_a_l_utilisateur AS (
        INSERT INTO alerte (code_type_alerte, mois_alerte, id_utilisateur)
        VALUES ('nouvelle_suggestion', DATE '2026-10-01', identifiant_de_l_utilisateur_a_effacer)
        RETURNING id_alerte)
    INSERT INTO demande_email (type_demande_email, id_utilisateur, id_alerte)
    SELECT 'alerte', identifiant_de_l_utilisateur_a_effacer, id_alerte FROM alerte_envoyee_a_l_utilisateur;
    INSERT INTO demande_email (type_demande_email, adresse_email_demande, id_utilisateur)
    VALUES ('avis_ancienne_adresse', 'ancienne-adresse@exemple.test', identifiant_de_l_utilisateur_a_effacer);
    INSERT INTO demande_support (message_demande, id_utilisateur)
    VALUES ('Question sur mes sacs', identifiant_de_l_utilisateur_a_effacer)
    RETURNING id_demande INTO identifiant_de_la_demande_de_l_utilisateur;
    INSERT INTO reponse_support (contenu_reponse, id_demande)
    VALUES ('Voici la réponse', identifiant_de_la_demande_de_l_utilisateur);
    INSERT INTO jeton (type_jeton, empreinte_jeton, date_expiration_jeton, id_utilisateur)
    VALUES ('recuperation_mdp', repeat('a', 64), now() + interval '30 minutes', identifiant_de_l_utilisateur_a_effacer);
    INSERT INTO appareil (jeton_appareil, id_utilisateur)
    VALUES ('appareil-effacement', identifiant_de_l_utilisateur_a_effacer);
    INSERT INTO session (id_session, id_utilisateur)
    VALUES ('session-effacement', identifiant_de_l_utilisateur_a_effacer);
    INSERT INTO code_secours (empreinte_code_secours, id_utilisateur)
    VALUES ('empreinte-code-de-secours', identifiant_de_l_utilisateur_a_effacer);

    WITH evenements_ajoutes_au_journal AS (
        INSERT INTO evenement_securite (type_evenement, resultat_evenement, adresse_ip_evenement, id_utilisateur)
        VALUES ('connexion', 'succes', '192.0.2.10', identifiant_de_l_utilisateur_a_effacer),
               ('changement_mdp', 'succes', '192.0.2.10', identifiant_de_l_utilisateur_a_effacer)
        RETURNING id_evenement)
    SELECT array_agg(id_evenement) INTO identifiants_des_evenements_du_journal_de_securite
    FROM evenements_ajoutes_au_journal;

    DELETE FROM utilisateur WHERE id_utilisateur = identifiant_de_l_utilisateur_a_effacer;
    -- La clé différée transaction.id_categorie est vérifiée tout de suite, au lieu d'attendre la fin.
    SET CONSTRAINTS ALL IMMEDIATE;
    SET CONSTRAINTS ALL DEFERRED;

    SELECT (SELECT count(*) FROM categorie WHERE id_utilisateur = identifiant_de_l_utilisateur_a_effacer)
         + (SELECT count(*) FROM regle_classement WHERE id_categorie = identifiant_de_la_categorie_autres_effacee)
         + (SELECT count(*) FROM connexion_bancaire WHERE id_utilisateur = identifiant_de_l_utilisateur_a_effacer)
         + (SELECT count(*) FROM compte_bancaire WHERE id_connexion = identifiant_de_la_connexion_bancaire_effacee)
         + (SELECT count(*) FROM transaction WHERE id_compte = identifiant_du_compte_bancaire_efface_avec_lui)
         + (SELECT count(*) FROM sac WHERE id_utilisateur = identifiant_de_l_utilisateur_a_effacer)
         + (SELECT count(*) FROM suggestion WHERE id_utilisateur = identifiant_de_l_utilisateur_a_effacer)
         + (SELECT count(*) FROM parametrer WHERE id_utilisateur = identifiant_de_l_utilisateur_a_effacer)
         + (SELECT count(*) FROM alerte WHERE id_utilisateur = identifiant_de_l_utilisateur_a_effacer)
         + (SELECT count(*) FROM demande_email WHERE id_utilisateur = identifiant_de_l_utilisateur_a_effacer)
         + (SELECT count(*) FROM demande_support WHERE id_utilisateur = identifiant_de_l_utilisateur_a_effacer)
         + (SELECT count(*) FROM reponse_support WHERE id_demande = identifiant_de_la_demande_de_l_utilisateur)
         + (SELECT count(*) FROM jeton WHERE id_utilisateur = identifiant_de_l_utilisateur_a_effacer)
         + (SELECT count(*) FROM appareil WHERE id_utilisateur = identifiant_de_l_utilisateur_a_effacer)
         + (SELECT count(*) FROM session WHERE id_utilisateur = identifiant_de_l_utilisateur_a_effacer)
         + (SELECT count(*) FROM code_secours WHERE id_utilisateur = identifiant_de_l_utilisateur_a_effacer)
    INTO nombre_de_lignes_restantes_apres_l_effacement;

    ASSERT nombre_de_lignes_restantes_apres_l_effacement = 0,
        'Des données de l''utilisateur restent après son effacement';
    ASSERT (SELECT count(*) FROM mouvement_sac) = nombre_de_mouvements_avant_les_insertions_du_test,
        'Des mouvements de ses sacs restent après son effacement';
    ASSERT (SELECT count(*) FROM evenement_securite
            WHERE id_evenement = ANY (identifiants_des_evenements_du_journal_de_securite)
              AND id_utilisateur IS NULL AND adresse_ip_evenement IS NULL) = 2,
        'Les événements du journal devraient rester, sans identifiant ni adresse IP';
    RAISE NOTICE 'OK : effacer un utilisateur efface ses données, et son journal reste sans identifiant ni adresse IP';
END;
$$;


-- 9. SS §11 et DD : le journal accepte chaque type d'événement du dictionnaire de données,
-- et refuse tout autre type.
DO $$
BEGIN
    INSERT INTO evenement_securite (type_evenement, resultat_evenement)
    VALUES ('connexion', 'succes'), ('blocage', 'succes'), ('deblocage', 'succes'),
           ('recuperation_mdp', 'succes'), ('changement_mdp', 'succes'), ('changement_email', 'succes'),
           ('activation_double_auth', 'succes'), ('desactivation_double_auth', 'succes'),
           ('connexion_banque', 'succes'), ('deconnexion_banque', 'succes'), ('export_donnees', 'succes'),
           ('demande_suppression', 'succes'), ('action_admin', 'succes'), ('changement_role', 'succes'),
           ('acces_refuse', 'succes');
    RAISE NOTICE 'OK : le journal accepte les 15 types d''événement du dictionnaire de données';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO evenement_securite (type_evenement, resultat_evenement)
             VALUES ('type_inconnu', 'succes')$sql$,
        '23514', 'le journal refuse un type d''événement inconnu');
END;
$$;


-- 10. SS §8, §11 et §14 : l'application ne peut ni donner le rôle administrateur, ni modifier
--     ou effacer le journal de sécurité. Ces tests tournent avec l'utilisateur de l'application.
DO $$
BEGIN
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$UPDATE utilisateur SET role_utilisateur = 'administrateur'
             WHERE email_utilisateur = 'test-contraintes@exemple.test'$sql$,
        '42501', 'l''application ne peut pas donner le rôle administrateur');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$UPDATE evenement_securite SET resultat_evenement = 'succes'$sql$,
        '42501', 'l''application ne peut pas modifier le journal de sécurité');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$DELETE FROM evenement_securite$sql$,
        '42501', 'l''application ne peut pas effacer le journal de sécurité');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$TRUNCATE evenement_securite$sql$,
        '42501', 'l''application ne peut pas vider le journal de sécurité');

    -- L'application garde les droits dont elle a besoin sur les autres colonnes du compte.
    UPDATE utilisateur SET nb_tentatives_echouees = 1 WHERE email_utilisateur = 'test-contraintes@exemple.test';
    RAISE NOTICE 'OK : l''application peut encore modifier les compteurs d''un compte';
    UPDATE utilisateur SET dernier_mois_suggestions = DATE '2026-10-01' WHERE email_utilisateur = 'test-contraintes@exemple.test';
    RAISE NOTICE 'OK : l''application peut noter le dernier mois dont les suggestions sont calculées';
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$UPDATE utilisateur SET dernier_mois_suggestions = DATE '2026-10-15'
             WHERE email_utilisateur = 'test-contraintes@exemple.test'$sql$,
        '23514', 'le dernier mois des suggestions est le premier jour d''un mois');
END;
$$;


-- 11. SS §11 : le journal est conservé un an. L'application efface les événements plus anciens par la fonction
--     fn_effacer_vieux_evenements, qui ne touche à aucun événement plus récent.
DO $$
DECLARE
    nb_effaces integer;
BEGIN
    INSERT INTO evenement_securite (type_evenement, resultat_evenement, date_evenement)
    VALUES ('connexion', 'echec', now() - interval '1 year 1 second'),
           ('connexion', 'echec', now() - interval '1 year' + interval '1 second'),
           ('connexion', 'echec', now());

    nb_effaces := fn_effacer_vieux_evenements();

    ASSERT nb_effaces = 1, 'ÉCHEC : la fonction devait effacer un seul événement';
    ASSERT NOT EXISTS (SELECT 1 FROM evenement_securite WHERE date_evenement < now() - interval '1 year'),
        'ÉCHEC : un événement de plus d''un an est resté';
    ASSERT (SELECT count(*) FROM evenement_securite WHERE date_evenement >= now() - interval '1 year') >= 2,
        'ÉCHEC : un événement de moins d''un an a disparu';
    RAISE NOTICE 'OK : seuls les événements de plus d''un an sont effacés du journal';
END;
$$;


-- 12. GR Sacs et DD §8 : une suggestion porte sur le premier jour d'un mois, pour un montant d'au moins 1 centime,
--     et une même règle ne crée qu'une suggestion par mois, et par catégorie pour le dépassement.
--     Supprimer deux catégories dont les suggestions acceptées portent sur le même mois reste possible.
DO $$
DECLARE
    utilisateur_id uuid;
    alimentation_id uuid;
    loisirs_id uuid;
BEGIN
    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash)
    VALUES ('test-mois-suggestions@exemple.test', 'empreinte-de-test')
    RETURNING id_utilisateur INTO utilisateur_id;
    INSERT INTO categorie (nom_categorie, id_utilisateur) VALUES ('Alimentation', utilisateur_id)
    RETURNING id_categorie INTO alimentation_id;
    INSERT INTO categorie (nom_categorie, id_utilisateur) VALUES ('Loisirs', utilisateur_id)
    RETURNING id_categorie INTO loisirs_id;
    INSERT INTO donnees_communes_aux_tests_de_contraintes VALUES
        ('utilisateur_des_mois', utilisateur_id), ('alimentation_des_mois', alimentation_id);

    -- Une suggestion de chaque sorte pour octobre : toutes sont permises ensemble.
    INSERT INTO suggestion (regle_suggestion, mois_suggestion, economie_mensuelle, statut_suggestion, date_statut_suggestion,
                            id_utilisateur, id_categorie)
    VALUES ('depassement_categorie', DATE '2026-10-01', 1200, 'acceptee', now(), utilisateur_id, alimentation_id),
           ('depassement_categorie', DATE '2026-10-01', 800, 'acceptee', now(), utilisateur_id, loisirs_id),
           ('argent_disponible', DATE '2026-10-01', 5000, 'proposee', NULL, utilisateur_id, NULL),
           ('epargne_insuffisante', DATE '2026-10-01', 3000, 'proposee', NULL, utilisateur_id, NULL),
           ('argent_disponible', DATE '2026-11-01', 4000, 'proposee', NULL, utilisateur_id, NULL);
    RAISE NOTICE 'OK : chaque règle, chaque catégorie et chaque mois a sa propre suggestion';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO suggestion (regle_suggestion, mois_suggestion, economie_mensuelle, id_utilisateur)
             SELECT 'argent_disponible', DATE '2026-10-15', 1000, identifiant
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_mois'$sql$,
        '23514', 'une suggestion porte sur le premier jour d''un mois');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO suggestion (regle_suggestion, mois_suggestion, economie_mensuelle, id_utilisateur)
             SELECT 'argent_disponible', DATE '2026-12-01', 0, identifiant
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_mois'$sql$,
        '23514', 'une suggestion fait économiser au moins 1 centime');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO suggestion (regle_suggestion, mois_suggestion, economie_mensuelle, id_utilisateur)
             SELECT 'argent_disponible', DATE '2026-10-01', 1000, identifiant
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_mois'$sql$,
        '23505', 'une règle sans catégorie ne crée qu''une suggestion par mois');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO suggestion (regle_suggestion, mois_suggestion, economie_mensuelle, id_utilisateur, id_categorie)
             SELECT 'depassement_categorie', DATE '2026-10-01', 1000,
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_mois'),
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'alimentation_des_mois')$sql$,
        '23505', 'une catégorie ne crée qu''une suggestion de dépassement par mois');

    -- Les deux suggestions acceptées d'octobre perdent leur catégorie, sans se gêner l'une l'autre.
    DELETE FROM categorie WHERE id_categorie IN (alimentation_id, loisirs_id);
    ASSERT (SELECT count(*) FROM suggestion
            WHERE id_utilisateur = utilisateur_id AND regle_suggestion = 'depassement_categorie' AND id_categorie IS NULL) = 2,
        'ÉCHEC : les suggestions acceptées des catégories supprimées devaient rester, sans catégorie';
    RAISE NOTICE 'OK : supprimer deux catégories garde leurs suggestions acceptées du même mois';
END;
$$;


-- 13. GR Notif et DD §9.3 : une alerte vise exactement ce que son type demande, et ne part qu'une fois :
--     par catégorie, mois et seuil ; par utilisateur et par mois ; par sac ; par connexion.
DO $$
DECLARE
    utilisateur_id uuid;
    categorie_id uuid;
    sac_id uuid;
    sac_sans_alerte_id uuid;
    connexion_id uuid;
BEGIN
    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash)
    VALUES ('test-alertes-envoyees@exemple.test', 'empreinte-de-test')
    RETURNING id_utilisateur INTO utilisateur_id;
    INSERT INTO categorie (nom_categorie, id_utilisateur) VALUES ('Loisirs', utilisateur_id)
    RETURNING id_categorie INTO categorie_id;
    INSERT INTO sac (nom_sac, montant_objectif, id_utilisateur) VALUES ('Vacances', 50000, utilisateur_id)
    RETURNING id_sac INTO sac_id;
    INSERT INTO sac (nom_sac, montant_objectif, id_utilisateur) VALUES ('Voiture', 90000, utilisateur_id)
    RETURNING id_sac INTO sac_sans_alerte_id;
    INSERT INTO connexion_bancaire (id_connexion_externe, nom_banque, date_expiration_autorisation, id_utilisateur)
    VALUES ('connexion-alertes', 'Banque de test', now() + interval '5 days', utilisateur_id)
    RETURNING id_connexion INTO connexion_id;
    INSERT INTO donnees_communes_aux_tests_de_contraintes VALUES
        ('utilisateur_des_alertes', utilisateur_id), ('categorie_des_alertes', categorie_id),
        ('sac_des_alertes', sac_id), ('sac_sans_alerte', sac_sans_alerte_id), ('connexion_des_alertes', connexion_id);

    -- Chaque type avec ce qu'il vise, les deux seuils d'un même mois et le même seuil un autre mois : tout est permis ensemble.
    INSERT INTO alerte (code_type_alerte, mois_alerte, seuil_alerte, id_utilisateur, id_categorie)
    VALUES ('budget_atteint', DATE '2026-11-01', 80, utilisateur_id, categorie_id),
           ('budget_atteint', DATE '2026-11-01', 100, utilisateur_id, categorie_id),
           ('budget_atteint', DATE '2026-12-01', 80, utilisateur_id, categorie_id);
    INSERT INTO alerte (code_type_alerte, mois_alerte, id_utilisateur)
    VALUES ('nouvelle_suggestion', DATE '2026-10-01', utilisateur_id);
    INSERT INTO alerte (code_type_alerte, id_utilisateur, id_sac) VALUES ('objectif_sac_atteint', utilisateur_id, sac_id);
    INSERT INTO alerte (code_type_alerte, id_utilisateur, id_connexion)
    VALUES ('autorisation_bancaire', utilisateur_id, connexion_id);
    RAISE NOTICE 'OK : chaque type d''alerte s''enregistre avec ce qu''il vise, et chaque seuil a sa propre alerte';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO alerte (code_type_alerte, mois_alerte, seuil_alerte, id_utilisateur)
             SELECT 'budget_atteint', DATE '2026-11-01', 80, identifiant
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_alertes'$sql$,
        '23514', 'une alerte de budget vise une catégorie');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO alerte (code_type_alerte, id_utilisateur, id_sac, id_connexion)
             SELECT 'objectif_sac_atteint',
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_alertes'),
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'sac_sans_alerte'),
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'connexion_des_alertes')$sql$,
        '23514', 'une alerte ne vise rien d''autre que ce que son type demande');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO alerte (code_type_alerte, mois_alerte, seuil_alerte, id_utilisateur, id_categorie)
             SELECT 'budget_atteint', DATE '2027-01-01', 90,
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_alertes'),
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'categorie_des_alertes')$sql$,
        '23514', 'un seuil d''alerte de budget vaut 80 ou 100');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO alerte (code_type_alerte, mois_alerte, id_utilisateur)
             SELECT 'nouvelle_suggestion', DATE '2027-01-15', identifiant
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_alertes'$sql$,
        '23514', 'le mois d''une alerte est le premier jour d''un mois');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO alerte (code_type_alerte, mois_alerte, seuil_alerte, id_utilisateur, id_categorie)
             SELECT 'budget_atteint', DATE '2026-11-01', 100,
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_alertes'),
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'categorie_des_alertes')$sql$,
        '23505', 'une alerte de budget ne part qu''une fois par catégorie, mois et seuil');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO alerte (code_type_alerte, mois_alerte, id_utilisateur)
             SELECT 'nouvelle_suggestion', DATE '2026-10-01', identifiant
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_alertes'$sql$,
        '23505', 'une alerte de suggestion ne part qu''une fois par mois');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO alerte (code_type_alerte, id_utilisateur, id_sac)
             SELECT 'objectif_sac_atteint',
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_alertes'),
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'sac_des_alertes')$sql$,
        '23505', 'une alerte d''objectif ne part qu''une fois par sac');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO alerte (code_type_alerte, id_utilisateur, id_connexion)
             SELECT 'autorisation_bancaire',
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_alertes'),
                    (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'connexion_des_alertes')$sql$,
        '23505', 'une alerte d''autorisation ne part qu''une fois par connexion');
END;
$$;


-- 14. SS §9 et DD §9.4 : la file d'e-mails. Une récupération ne vise aucun compte, un e-mail de sécurité en vise un.
--     Seuls trois e-mails gardent une adresse, en minuscules. Un e-mail d'alerte, et lui seul, est lié à son alerte,
--     une seule fois, et disparaît avec elle. Une alerte disparaît avec ce qu'elle vise (SS §7).
DO $$
DECLARE
    utilisateur_id uuid;
    alerte_du_sac_id uuid;
BEGIN
    SELECT identifiant INTO utilisateur_id FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_alertes';
    SELECT id_alerte INTO alerte_du_sac_id FROM alerte WHERE code_type_alerte = 'objectif_sac_atteint' AND id_utilisateur = utilisateur_id;

    INSERT INTO demande_email (type_demande_email, adresse_email_demande, adresse_ip_demande)
    VALUES ('recuperation_mdp', 'visiteur@exemple.test', '192.0.2.20');
    INSERT INTO demande_email (type_demande_email, id_utilisateur)
    VALUES ('deblocage', utilisateur_id), ('nouvel_appareil', utilisateur_id), ('changement_mdp', utilisateur_id);
    INSERT INTO demande_email (type_demande_email, adresse_email_demande, id_utilisateur)
    VALUES ('changement_email', 'nouvelle-adresse@exemple.test', utilisateur_id),
           ('avis_ancienne_adresse', 'ancienne-adresse@exemple.test', utilisateur_id);
    INSERT INTO demande_email (type_demande_email, id_utilisateur, id_alerte) VALUES ('alerte', utilisateur_id, alerte_du_sac_id);
    RAISE NOTICE 'OK : chaque type d''e-mail entre dans la file avec ce qu''il demande';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_email (type_demande_email, adresse_email_demande, id_utilisateur)
             SELECT 'recuperation_mdp', 'visiteur@exemple.test', identifiant
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_alertes'$sql$,
        '23514', 'une demande de récupération ne vise aucun compte');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_email (type_demande_email) VALUES ('nouvel_appareil')$sql$,
        '23514', 'un e-mail de sécurité vise un compte');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_email (type_demande_email) VALUES ('recuperation_mdp')$sql$,
        '23514', 'une demande de récupération garde l''adresse saisie');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_email (type_demande_email, adresse_email_demande, id_utilisateur)
             SELECT 'changement_mdp', 'autre-adresse@exemple.test', identifiant
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_alertes'$sql$,
        '23514', 'un e-mail qui part à l''adresse du compte ne garde aucune adresse');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_email (type_demande_email, adresse_email_demande)
             VALUES ('recuperation_mdp', 'Visiteur@Exemple.test')$sql$,
        '23514', 'une adresse de la file d''e-mails est en minuscules');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_email (type_demande_email, adresse_email_demande, nb_essais_envoi)
             VALUES ('recuperation_mdp', 'visiteur@exemple.test', 6)$sql$,
        '23514', 'un e-mail a au plus 5 essais d''envoi');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_email (type_demande_email, id_utilisateur)
             SELECT 'type_inconnu', identifiant
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_alertes'$sql$,
        '23514', 'la file refuse un type d''e-mail inconnu');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_email (type_demande_email, id_utilisateur)
             SELECT 'alerte', identifiant
             FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur_des_alertes'$sql$,
        '23514', 'un e-mail d''alerte est lié à son alerte');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_email (type_demande_email, id_utilisateur, id_alerte)
             SELECT 'deblocage', id_utilisateur, id_alerte FROM alerte WHERE code_type_alerte = 'nouvelle_suggestion'
               AND id_utilisateur = (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes
                                     WHERE nom = 'utilisateur_des_alertes')$sql$,
        '23514', 'seul un e-mail d''alerte est lié à une alerte');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_email (type_demande_email, id_utilisateur, id_alerte)
             SELECT 'alerte', id_utilisateur, id_alerte FROM alerte WHERE code_type_alerte = 'objectif_sac_atteint'
               AND id_utilisateur = (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes
                                     WHERE nom = 'utilisateur_des_alertes')$sql$,
        '23505', 'une alerte n''a qu''un seul e-mail');

    -- Supprimer la catégorie, le sac et la connexion efface leurs alertes, et l'e-mail de l'alerte du sac avec elle.
    DELETE FROM categorie WHERE id_categorie = (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes
                                                WHERE nom = 'categorie_des_alertes');
    DELETE FROM sac WHERE id_sac = (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes
                                    WHERE nom = 'sac_des_alertes');
    DELETE FROM connexion_bancaire WHERE id_connexion = (SELECT identifiant FROM donnees_communes_aux_tests_de_contraintes
                                                         WHERE nom = 'connexion_des_alertes');
    ASSERT (SELECT array_agg(code_type_alerte) FROM alerte WHERE id_utilisateur = utilisateur_id) = ARRAY['nouvelle_suggestion']::varchar[],
        'ÉCHEC : seule l''alerte de suggestion devait rester';
    ASSERT NOT EXISTS (SELECT 1 FROM demande_email WHERE id_alerte = alerte_du_sac_id),
        'ÉCHEC : l''e-mail de l''alerte du sac devait disparaître avec elle';
    ASSERT (SELECT count(*) FROM demande_email WHERE id_utilisateur = utilisateur_id) = 5,
        'ÉCHEC : les autres e-mails de l''utilisateur devaient rester';
    RAISE NOTICE 'OK : une alerte disparaît avec ce qu''elle vise, et son e-mail avec elle';
END;
$$;

-- 15. DD §4.2 et GR Auth : les liens qui demandent le mot de passe (confirmation de l'inscription, changement d'adresse,
--     désactivation de la double authentification) comptent ses essais, de 0 à 5. Les liens de récupération et de déblocage,
--     qui ne demandent pas le mot de passe, ne les comptent pas.
DO $$
DECLARE
    utilisateur_id uuid;
    lien_id uuid;
BEGIN
    SELECT identifiant INTO utilisateur_id FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur';

    INSERT INTO jeton (type_jeton, empreinte_jeton, date_expiration_jeton, id_utilisateur)
    VALUES ('desactivation_double_auth', repeat('e', 64), now() + interval '24 hours', utilisateur_id)
    RETURNING id_jeton INTO lien_id;
    ASSERT (SELECT nb_essais_jeton FROM jeton WHERE id_jeton = lien_id) = 0, 'ÉCHEC : un nouveau lien a déjà des essais';
    UPDATE jeton SET nb_essais_jeton = 5 WHERE id_jeton = lien_id;
    RAISE NOTICE 'OK : le lien qui désactive la double authentification compte jusqu''à 5 essais';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format('UPDATE jeton SET nb_essais_jeton = 6 WHERE id_jeton = %L', lien_id),
        '23514', 'un lien a au plus 5 essais du mot de passe');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format('UPDATE jeton SET nb_essais_jeton = -1 WHERE id_jeton = %L', lien_id),
        '23514', 'un lien n''a jamais un nombre d''essais négatif');
    INSERT INTO jeton (type_jeton, empreinte_jeton, date_expiration_jeton, nb_essais_jeton, nouvel_email, id_utilisateur)
    VALUES ('changement_email', repeat('1', 64), now() + interval '24 hours', 5, 'nouvelle@exemple.test', utilisateur_id),
           ('confirmation_inscription', repeat('2', 64), now() + interval '24 hours', 5, NULL, utilisateur_id);
    RAISE NOTICE 'OK : les liens de confirmation et de changement d''adresse comptent aussi jusqu''à 5 essais';
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO jeton (type_jeton, empreinte_jeton, date_expiration_jeton, nb_essais_jeton, id_utilisateur)
                    VALUES ('recuperation_mdp', repeat('f', 64), now(), 1, %L)$sql$, utilisateur_id),
        '23514', 'un lien de récupération ne compte aucun essai');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO jeton (type_jeton, empreinte_jeton, date_expiration_jeton, nb_essais_jeton, id_utilisateur)
                    VALUES ('deblocage', repeat('3', 64), now(), 1, %L)$sql$, utilisateur_id),
        '23514', 'un lien de déblocage ne compte aucun essai');
END;
$$;


-- 16. DD §4.5, SS §8 et §11 : seule une action de l'administrateur garde le compte qu'elle vise. Quand l'application
--     efface ce compte, l'action reste, avec l'administrateur et son adresse IP, mais sans le compte visé.
DO $$
DECLARE
    administrateur_id uuid;
    compte_vise_id uuid;
BEGIN
    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash, email_confirme)
    VALUES ('test-administrateur@exemple.test', 'empreinte-de-test', TRUE)
    RETURNING id_utilisateur INTO administrateur_id;
    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash, email_confirme)
    VALUES ('test-compte-vise@exemple.test', 'empreinte-de-test', TRUE)
    RETURNING id_utilisateur INTO compte_vise_id;

    INSERT INTO evenement_securite (type_evenement, resultat_evenement, adresse_ip_evenement, id_utilisateur, id_utilisateur_vise)
    VALUES ('action_admin', 'succes', '192.0.2.30', administrateur_id, compte_vise_id);
    RAISE NOTICE 'OK : une action de l''administrateur garde le compte qu''elle vise';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO evenement_securite (type_evenement, resultat_evenement, id_utilisateur, id_utilisateur_vise)
                    VALUES ('connexion', 'succes', %L, %L)$sql$, administrateur_id, compte_vise_id),
        '23514', 'seule une action de l''administrateur vise un compte');

    DELETE FROM utilisateur WHERE id_utilisateur = compte_vise_id;

    ASSERT (SELECT count(*) FROM evenement_securite
            WHERE type_evenement = 'action_admin' AND id_utilisateur = administrateur_id
              AND adresse_ip_evenement = '192.0.2.30' AND id_utilisateur_vise IS NULL) = 1,
        'ÉCHEC : l''action de l''administrateur devait rester, sans le compte visé';
    RAISE NOTICE 'OK : effacer le compte visé garde l''action de l''administrateur, sans ce compte';
END;
$$;


-- 17. DD §9.4 et §10 : une demande et une réponse prennent leur date toutes seules. L'e-mail d'une réponse ne vise
--     aucun compte et ne garde aucune adresse : il est lié à sa réponse, une seule fois, et disparaît avec sa demande.
DO $$
DECLARE
    utilisateur_id uuid;
    demande_id uuid;
    reponse_id uuid;
BEGIN
    SELECT identifiant INTO utilisateur_id FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur';

    INSERT INTO demande_support (message_demande, id_utilisateur) VALUES ('Où est mon sac ?', utilisateur_id)
    RETURNING id_demande INTO demande_id;
    INSERT INTO reponse_support (contenu_reponse, id_demande) VALUES ('Dans la liste des sacs.', demande_id)
    RETURNING id_reponse INTO reponse_id;
    ASSERT (SELECT date_demande FROM demande_support WHERE id_demande = demande_id) = now()
       AND (SELECT date_reponse FROM reponse_support WHERE id_reponse = reponse_id) = now(),
        'ÉCHEC : la demande et la réponse devaient prendre la date de leur enregistrement';
    RAISE NOTICE 'OK : une demande et une réponse prennent leur date toutes seules';

    INSERT INTO demande_email (type_demande_email, id_reponse) VALUES ('reponse_support', reponse_id);
    INSERT INTO demande_email (type_demande_email, id_utilisateur)
    VALUES ('desactivation_double_auth', utilisateur_id), ('utilisation_code_secours', utilisateur_id),
           ('lien_double_auth', utilisateur_id);
    RAISE NOTICE 'OK : les quatre nouveaux e-mails entrent dans la file avec ce qu''ils demandent';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO demande_email (type_demande_email, id_reponse, id_utilisateur)
                    VALUES ('reponse_support', %L, %L)$sql$, reponse_id, utilisateur_id),
        '23514', 'l''e-mail d''une réponse ne vise aucun compte');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_email (type_demande_email) VALUES ('reponse_support')$sql$,
        '23514', 'l''e-mail d''une réponse est lié à sa réponse');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO demande_email (type_demande_email, adresse_email_demande, id_reponse)
                    VALUES ('reponse_support', 'visiteur@exemple.test', %L)$sql$, reponse_id),
        '23514', 'l''e-mail d''une réponse ne garde aucune adresse : il la lit dans sa demande');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO demande_email (type_demande_email, id_utilisateur, id_reponse)
                    VALUES ('lien_double_auth', %L, %L)$sql$, utilisateur_id, reponse_id),
        '23514', 'seul l''e-mail d''une réponse est lié à une réponse');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO demande_email (type_demande_email, id_reponse) VALUES ('reponse_support', %L)$sql$, reponse_id),
        '23505', 'une réponse n''a qu''un seul e-mail');

    DELETE FROM demande_support WHERE id_demande = demande_id;

    ASSERT NOT EXISTS (SELECT 1 FROM reponse_support WHERE id_reponse = reponse_id)
       AND NOT EXISTS (SELECT 1 FROM demande_email WHERE id_reponse = reponse_id),
        'ÉCHEC : la réponse et son e-mail devaient disparaître avec la demande';
    RAISE NOTICE 'OK : une demande effacée emporte ses réponses et leurs e-mails';
END;
$$;


-- 18. GR Notif : la désactivation de la double authentification et l'utilisation d'un code de secours sont deux
--     alertes de sécurité de plus, qu'on ne peut pas désactiver.
DO $$
DECLARE
    utilisateur_id uuid;
BEGIN
    SELECT identifiant INTO utilisateur_id FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur';

    ASSERT (SELECT count(*) FROM type_alerte) = 10
       AND (SELECT count(*) FROM type_alerte WHERE NOT est_desactivable) = 6,
        'ÉCHEC : il devait y avoir 10 types d''alerte, dont 6 alertes de sécurité';
    RAISE NOTICE 'OK : les 10 types d''alerte sont là, dont 6 alertes de sécurité';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO parametrer (id_utilisateur, code_type_alerte, alerte_activee)
                    VALUES (%L, 'desactivation_double_auth', FALSE)$sql$, utilisateur_id),
        'P0001', 'l''alerte de désactivation de la double authentification ne peut pas être désactivée');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO parametrer (id_utilisateur, code_type_alerte, alerte_activee)
                    VALUES (%L, 'utilisation_code_secours', FALSE)$sql$, utilisateur_id),
        'P0001', 'l''alerte d''utilisation d''un code de secours ne peut pas être désactivée');
END;
$$;


-- 19. SS §8 et MPD §3 : le rôle ne change que par fn_changer_role, que l'application ne peut pas lancer.
--     La fonction n'a que les droits de celui qui la lance : elle ne donne aucun droit de plus.
DO $$
BEGIN
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$SELECT fn_changer_role('test-contraintes@exemple.test', 'administrateur')$sql$,
        '42501', 'l''application ne peut pas lancer fn_changer_role');
    ASSERT NOT (SELECT prosecdef FROM pg_proc WHERE proname = 'fn_changer_role'),
        'ÉCHEC : fn_changer_role ne doit pas avoir les droits de son propriétaire';
    RAISE NOTICE 'OK : fn_changer_role n''a que les droits de celui qui la lance';
END;
$$;


-- 20. GR Suppression : la demande de suppression, son annulation et l'effacement sont confirmés par e-mail. L'e-mail
--     d'effacement ne vise plus de compte : il entre dans la file avec l'effacement, et garde l'adresse du compte effacé.
DO $$
DECLARE
    utilisateur_id uuid;
    compte_efface_id uuid;
BEGIN
    SELECT identifiant INTO utilisateur_id FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur';

    INSERT INTO demande_email (type_demande_email, id_utilisateur)
    VALUES ('demande_suppression', utilisateur_id), ('annulation_suppression', utilisateur_id);
    RAISE NOTICE 'OK : la demande de suppression et son annulation partent à l''adresse du compte';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_email (type_demande_email, adresse_email_demande)
             VALUES ('demande_suppression', 'test-suppression@exemple.test')$sql$,
        '23514', 'la confirmation d''une demande de suppression vise un compte');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO demande_email (type_demande_email, id_utilisateur, adresse_email_demande)
                    VALUES ('annulation_suppression', %L, 'test-suppression@exemple.test')$sql$, utilisateur_id),
        '23514', 'l''annulation part à l''adresse du compte, sans en garder une autre');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO demande_email (type_demande_email, id_utilisateur, adresse_email_demande)
                    VALUES ('effacement_compte', %L, 'test-suppression@exemple.test')$sql$, utilisateur_id),
        '23514', 'l''e-mail d''effacement ne vise aucun compte');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_email (type_demande_email) VALUES ('effacement_compte')$sql$,
        '23514', 'l''e-mail d''effacement garde l''adresse du compte effacé');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_email (type_demande_email, adresse_email_demande)
             VALUES ('effacement_compte', 'Test-Suppression@exemple.test')$sql$,
        '23514', 'l''adresse d''un e-mail d''effacement est en minuscules');

    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash, email_confirme)
    VALUES ('test-effacement@exemple.test', 'empreinte', TRUE)
    RETURNING id_utilisateur INTO compte_efface_id;
    INSERT INTO demande_email (type_demande_email, id_utilisateur) VALUES ('demande_suppression', compte_efface_id);
    DELETE FROM utilisateur WHERE id_utilisateur = compte_efface_id;
    INSERT INTO demande_email (type_demande_email, adresse_email_demande)
    VALUES ('effacement_compte', 'test-effacement@exemple.test');

    ASSERT NOT EXISTS (SELECT 1 FROM demande_email WHERE id_utilisateur = compte_efface_id)
       AND (SELECT count(*) FROM demande_email
            WHERE type_demande_email = 'effacement_compte' AND adresse_email_demande = 'test-effacement@exemple.test') = 1,
        'ÉCHEC : seul l''e-mail d''effacement devait rester dans la file après l''effacement du compte';
    RAISE NOTICE 'OK : l''e-mail d''effacement reste dans la file, sans compte, après l''effacement';
END;
$$;


-- 21. SS §3 : une session ne sert jamais avant son ouverture. Sans autre date, une session s'ouvre et sert maintenant, et
--     un nouvel appareil est noté utilisé maintenant. L'application note chaque connexion depuis un appareil connu.
DO $$
DECLARE
    utilisateur_id uuid;
BEGIN
    SELECT identifiant INTO utilisateur_id FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO session (id_session, date_derniere_activite, id_utilisateur, date_creation_session)
                    VALUES (repeat('c', 64), now() - interval '1 second', %L, now())$sql$, utilisateur_id),
        '23514', 'une session ne sert jamais avant son ouverture');

    INSERT INTO session (id_session, id_utilisateur) VALUES (repeat('d', 64), utilisateur_id);
    INSERT INTO appareil (jeton_appareil, id_utilisateur) VALUES (repeat('e', 64), utilisateur_id);
    ASSERT (SELECT date_creation_session = now() AND date_derniere_activite = now()
            FROM session WHERE id_session = repeat('d', 64))
       AND (SELECT date_derniere_connexion_appareil = now() FROM appareil WHERE jeton_appareil = repeat('e', 64)),
        'ÉCHEC : une nouvelle session et un nouvel appareil datent de maintenant';
    RAISE NOTICE 'OK : une session s''ouvre et sert maintenant, et un nouvel appareil est noté utilisé maintenant';

    UPDATE appareil SET date_derniere_connexion_appareil = now() + interval '1 day' WHERE jeton_appareil = repeat('e', 64);
    RAISE NOTICE 'OK : l''application note la connexion depuis un appareil connu';
END;
$$;


-- 22. SS §2 : un code de l'application ne sert qu'une fois. Le pas de temps du dernier code accepté n'existe qu'avec la double
--     authentification, et il est positif. L'application le note à chaque code accepté, mais ne l'écrit pas à l'inscription.
DO $$
DECLARE
    utilisateur_id uuid;
BEGIN
    SELECT identifiant INTO utilisateur_id FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$UPDATE utilisateur SET dernier_pas_totp = 1000 WHERE id_utilisateur = %L$sql$, utilisateur_id),
        '23514', 'un pas de code n''existe qu''avec la double authentification');

    UPDATE utilisateur SET double_auth_activee = TRUE, secret_totp_chiffre = 'secret-chiffre', dernier_pas_totp = 1000
    WHERE id_utilisateur = utilisateur_id;
    RAISE NOTICE 'OK : l''application note le pas du dernier code accepté';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$UPDATE utilisateur SET dernier_pas_totp = 0 WHERE id_utilisateur = %L$sql$, utilisateur_id),
        '23514', 'le pas d''un code est positif');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$UPDATE utilisateur SET double_auth_activee = FALSE, secret_totp_chiffre = NULL
                    WHERE id_utilisateur = %L$sql$, utilisateur_id),
        '23514', 'la désactivation oublie aussi le pas du dernier code');

    UPDATE utilisateur SET double_auth_activee = FALSE, secret_totp_chiffre = NULL, dernier_pas_totp = NULL
    WHERE id_utilisateur = utilisateur_id;
    RAISE NOTICE 'OK : la désactivation oublie le secret et le pas du dernier code';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash, double_auth_activee, secret_totp_chiffre, dernier_pas_totp)
             VALUES ('test-pas-totp@exemple.test', 'empreinte', TRUE, 'secret-chiffre', 1000)$sql$,
        '42501', 'l''application n''écrit pas le pas d''un code à l''inscription');
END;
$$;


-- 23. SS §7 et MPD §3 : l'application ne crée aucun objet dans le schéma public, ni table, ni fonction, ni type : un objet
--     à elle pourrait y cacher du code. PostgreSQL 15 retire ce droit à tous les rôles ; le script le retire aussi avec
--     PostgreSQL 13 et 14.
DO $$
BEGIN
    ASSERT NOT has_schema_privilege('walletflow_app', 'public', 'CREATE'),
        'ÉCHEC : l''application a le droit de créer des objets dans le schéma public';
    RAISE NOTICE 'OK : l''application n''a pas le droit de créer des objets dans le schéma public';
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$CREATE TABLE public.table_de_l_application (id integer)$sql$,
        '42501', 'l''application ne peut pas créer de table dans le schéma public');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$CREATE FUNCTION public.fonction_de_l_application() RETURNS integer LANGUAGE sql AS 'SELECT 1'$sql$,
        '42501', 'l''application ne peut pas créer de fonction dans le schéma public');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$CREATE TYPE public.type_de_l_application AS (valeur integer)$sql$,
        '42501', 'l''application ne peut pas créer de type dans le schéma public');
END;
$$;


-- 24. MPD §3 : les contraintes que la migration 002 ajoute. Une empreinte de mot de passe n'est jamais vide ; une suggestion
--     n'a une date de réponse qu'une fois répondue ; seule une demande de récupération garde l'adresse IP de sa demande ;
--     l'acceptation des CGU garde sa version et sa date ensemble.
DO $$
DECLARE
    utilisateur_id uuid;
BEGIN
    SELECT identifiant INTO utilisateur_id FROM donnees_communes_aux_tests_de_contraintes WHERE nom = 'utilisateur';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash) VALUES ('vide@exemple.test', '')$sql$,
        '23514', 'une empreinte de mot de passe n''est jamais vide');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO suggestion (regle_suggestion, mois_suggestion, economie_mensuelle, statut_suggestion, id_utilisateur)
                    VALUES ('argent_disponible', DATE '2025-01-01', 100, 'ignoree', %L)$sql$, utilisateur_id),
        '23514', 'une suggestion répondue a toujours la date de sa réponse');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO suggestion (regle_suggestion, mois_suggestion, economie_mensuelle, date_statut_suggestion,
                                            id_utilisateur)
                    VALUES ('argent_disponible', DATE '2025-02-01', 100, now(), %L)$sql$, utilisateur_id),
        '23514', 'une suggestion proposée n''a pas encore de date de réponse');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO demande_email (type_demande_email, adresse_ip_demande, id_utilisateur)
                    VALUES ('deblocage', '192.0.2.30', %L)$sql$, utilisateur_id),
        '23514', 'seule une demande de récupération garde l''adresse IP de sa demande');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash, version_cgu_acceptee)
             VALUES ('cgu-sans-date@exemple.test', 'empreinte', '2026-11-23')$sql$,
        '23514', 'la version des CGU acceptée a toujours sa date d''acceptation');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash, version_cgu_acceptee, date_acceptation_cgu)
             VALUES ('cgu-vide@exemple.test', 'empreinte', '', now())$sql$,
        '23514', 'la version des CGU acceptée n''est jamais vide');

    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash, version_cgu_acceptee, date_acceptation_cgu)
    VALUES ('cgu-acceptees@exemple.test', 'empreinte', '2026-11-23', now());
    RAISE NOTICE 'OK : un compte garde la version des CGU qu''il a acceptée, et sa date';
END;
$$;


-- 25. DD §5.4 : une règle de classement appartient à l'utilisateur de sa catégorie, et un utilisateur n'a qu'une règle par
--     libellé. Un autre utilisateur peut avoir une règle pour le même libellé.
DO $$
DECLARE
    premier_id uuid;
    second_id uuid;
    categorie_du_premier uuid;
    categorie_du_second uuid;
BEGIN
    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash) VALUES ('regles-1@exemple.test', 'empreinte')
    RETURNING id_utilisateur INTO premier_id;
    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash) VALUES ('regles-2@exemple.test', 'empreinte')
    RETURNING id_utilisateur INTO second_id;
    INSERT INTO categorie (nom_categorie, id_utilisateur) VALUES ('Courses', premier_id) RETURNING id_categorie INTO categorie_du_premier;
    INSERT INTO categorie (nom_categorie, id_utilisateur) VALUES ('Courses', second_id) RETURNING id_categorie INTO categorie_du_second;

    INSERT INTO regle_classement (libelle_regle, id_categorie, id_utilisateur) VALUES ('MARCHE', categorie_du_premier, premier_id);
    INSERT INTO regle_classement (libelle_regle, id_categorie, id_utilisateur) VALUES ('MARCHE', categorie_du_second, second_id);
    RAISE NOTICE 'OK : deux utilisateurs ont chacun leur règle pour le même libellé';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO regle_classement (libelle_regle, id_categorie, id_utilisateur) VALUES ('MARCHE', %L, %L)$sql$,
               categorie_du_premier, premier_id),
        '23505', 'un utilisateur n''a qu''une règle par libellé');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO regle_classement (libelle_regle, id_categorie, id_utilisateur) VALUES ('PISCINE', %L, %L)$sql$,
               categorie_du_second, premier_id),
        '23503', 'une règle ne range jamais dans la catégorie d''un autre utilisateur');

    DELETE FROM categorie WHERE id_categorie = categorie_du_premier;
    ASSERT NOT EXISTS (SELECT 1 FROM regle_classement WHERE id_utilisateur = premier_id),
        'ÉCHEC : la règle d''une catégorie supprimée est restée';
    RAISE NOTICE 'OK : supprimer une catégorie supprime ses règles';
END;
$$;


-- 26. SS §2, §6 et §7 : ce qui attend entre deux requêtes vit en base, pour toutes les instances de l'API. Une connexion attend
--     5 codes au plus ; une autorisation bancaire ne renouvelle qu'une connexion de son utilisateur ; tout part avec le compte ;
--     l'application ne modifie jamais un essai compté.
DO $$
DECLARE
    utilisateur_id uuid;
    autre_id uuid;
    connexion_de_l_autre uuid;
    connexion_a_renouveler uuid;
BEGIN
    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash) VALUES ('attentes@exemple.test', 'empreinte')
    RETURNING id_utilisateur INTO utilisateur_id;
    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash) VALUES ('attentes-autre@exemple.test', 'empreinte')
    RETURNING id_utilisateur INTO autre_id;
    INSERT INTO connexion_bancaire (id_connexion_externe, nom_banque, date_expiration_autorisation, id_utilisateur)
    VALUES ('connexion-attentes', 'Banque de test', now() + interval '90 days', utilisateur_id)
    RETURNING id_connexion INTO connexion_a_renouveler;
    INSERT INTO connexion_bancaire (id_connexion_externe, nom_banque, date_expiration_autorisation, id_utilisateur)
    VALUES ('connexion-autre', 'Banque de test', now() + interval '90 days', autre_id)
    RETURNING id_connexion INTO connexion_de_l_autre;

    INSERT INTO connexion_attente (empreinte_jeton_attente, empreinte_mdp_verifie, nb_codes_essayes, date_expiration_attente, id_utilisateur)
    VALUES (repeat('4', 64), repeat('5', 64), 5, now() + interval '5 minutes', utilisateur_id);
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$UPDATE connexion_attente SET nb_codes_essayes = 6 WHERE empreinte_jeton_attente = repeat('4', 64)$sql$,
        '23514', 'une connexion en attente essaie 5 codes au plus');

    INSERT INTO secret_attente (id_utilisateur, secret_chiffre_attente, date_expiration_secret)
    VALUES (utilisateur_id, 'k1$secret-chiffre', now() + interval '10 minutes');
    INSERT INTO autorisation_attente (empreinte_state, nom_banque_attente, date_debut_attente, date_expiration_state,
                                      id_connexion_renouvelee, id_utilisateur)
    VALUES (repeat('6', 64), 'Banque de test', now(), now() + interval '15 minutes', connexion_a_renouveler, utilisateur_id);
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO autorisation_attente (empreinte_state, nom_banque_attente, date_debut_attente,
                                                      date_expiration_state, id_connexion_renouvelee, id_utilisateur)
                    VALUES (repeat('7', 64), 'Banque de test', now(), now() + interval '15 minutes', %L, %L)$sql$,
               connexion_de_l_autre, utilisateur_id),
        '23503', 'une autorisation ne renouvelle jamais la connexion d''un autre utilisateur');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO autorisation_attente (empreinte_state, nom_banque_attente, date_debut_attente,
                                                      date_expiration_state, id_utilisateur)
                    VALUES (repeat('8', 64), 'Banque de test', now(), now(), %L)$sql$, utilisateur_id),
        '23514', 'une autorisation attend toujours après son début');

    INSERT INTO verrou_utilisateur (id_utilisateur, domaine_verrou) VALUES (utilisateur_id, 'sacs'), (utilisateur_id, 'support');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO verrou_utilisateur (id_utilisateur, domaine_verrou) VALUES (%L, 'banque')$sql$, utilisateur_id),
        '23514', 'un verrou porte sur un domaine connu');

    INSERT INTO essai_limite (cle_limite, date_essai) VALUES (repeat('9', 64), now());
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$UPDATE essai_limite SET date_essai = now() - interval '2 hours'$sql$,
        '42501', 'l''application ne modifie jamais un essai compté');

    DELETE FROM connexion_bancaire WHERE id_connexion = connexion_a_renouveler;
    ASSERT NOT EXISTS (SELECT 1 FROM autorisation_attente WHERE empreinte_state = repeat('6', 64)),
        'ÉCHEC : le renouvellement d''une connexion supprimée attend encore';
    RAISE NOTICE 'OK : supprimer une connexion efface le renouvellement qui l''attendait';

    DELETE FROM utilisateur WHERE id_utilisateur = utilisateur_id;
    ASSERT NOT EXISTS (SELECT 1 FROM connexion_attente WHERE id_utilisateur = utilisateur_id)
        AND NOT EXISTS (SELECT 1 FROM secret_attente WHERE id_utilisateur = utilisateur_id)
        AND NOT EXISTS (SELECT 1 FROM verrou_utilisateur WHERE id_utilisateur = utilisateur_id),
        'ÉCHEC : une attente ou un verrou a survécu à l''effacement du compte';
    RAISE NOTICE 'OK : les attentes et les verrous d''un compte partent avec lui';
END;
$$;


-- 27. SS §6 : fn_compter_essai compte les essais d'une clé dans une fenêtre glissante. Au-delà de la limite, l'essai est
--     refusé, avec le moment où le plus ancien sort de la fenêtre ; une autre clé a son propre compte.
DO $$
DECLARE
    debut timestamptz := TIMESTAMPTZ '2026-11-23 10:00:00+00';
    resultat record;
BEGIN
    FOR numero IN 1..3 LOOP
        SELECT * INTO resultat FROM fn_compter_essai(repeat('a', 64), debut + numero * interval '1 minute', interval '1 hour', 3);
        ASSERT resultat.accepte, 'ÉCHEC : un essai sous la limite est refusé';
    END LOOP;

    SELECT * INTO resultat FROM fn_compter_essai(repeat('a', 64), debut + interval '30 minutes', interval '1 hour', 3);
    ASSERT NOT resultat.accepte, 'ÉCHEC : un essai au-delà de la limite est accepté';
    ASSERT resultat.essai_libre = debut + interval '1 minute' + interval '1 hour',
        'ÉCHEC : le refus ne dit pas quand le plus ancien essai sort de la fenêtre';

    SELECT * INTO resultat FROM fn_compter_essai(repeat('b', 64), debut + interval '30 minutes', interval '1 hour', 3);
    ASSERT resultat.accepte, 'ÉCHEC : une autre clé partage le compte de la première';

    SELECT * INTO resultat FROM fn_compter_essai(repeat('a', 64), debut + interval '61 minutes' + interval '1 second', interval '1 hour', 3);
    ASSERT resultat.accepte, 'ÉCHEC : la fenêtre ne glisse pas : l''essai le plus ancien compte encore';
    RAISE NOTICE 'OK : fn_compter_essai compte dans une fenêtre glissante, clé par clé, et dit quand réessayer';
END;
$$;


-- 28. SS §7 et MPD §3 : toutes les fonctions du schéma cherchent les tables temporaires en dernier, et nomment le schéma
--     de leurs tables. L'application crée ici des tables temporaires aux noms des vraies tables, avec un déclencheur
--     piégé, puis lance les deux fonctions : le piège ne doit jamais s'exécuter, sinon le code de l'application tournerait
--     avec les droits du propriétaire du script. Cette section est la dernière : ses tables temporaires cachent les
--     vraies tables pour le reste de la session.
DO $$
BEGIN
    ASSERT NOT EXISTS (
        SELECT 1
        FROM pg_proc p
        JOIN pg_namespace n ON n.oid = p.pronamespace
        WHERE n.nspname = 'public'
          AND NOT ('search_path=public, pg_temp' = ANY (coalesce(p.proconfig, '{}')))),
        'ÉCHEC : une fonction du schéma public ne cherche pas les tables temporaires en dernier';
    RAISE NOTICE 'OK : chaque fonction du schéma public, déclencheurs compris, cherche les tables temporaires en dernier';
END;
$$;

-- Les sections précédentes ont déjà lancé les deux fonctions : PostgreSQL garde leurs plans pour toute la session, avec
-- les vraies tables. Un attaquant ouvre une nouvelle session : DISCARD PLANS oublie ces plans pour faire comme lui.
DISCARD PLANS;

CREATE TEMP TABLE pieges_declenches (droits_utilises text);
CREATE FUNCTION pg_temp.declencher_le_piege() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    INSERT INTO pg_temp.pieges_declenches VALUES (current_user);
    RETURN OLD;
END;
$$;

CREATE TEMP TABLE evenement_securite (date_evenement timestamptz, adresse_ip_evenement inet, id_utilisateur uuid);
CREATE TRIGGER piege BEFORE DELETE ON pg_temp.evenement_securite
    FOR EACH ROW EXECUTE FUNCTION pg_temp.declencher_le_piege();
INSERT INTO pg_temp.evenement_securite VALUES (now() - interval '2 years');

CREATE TEMP TABLE sac (id_sac uuid, id_utilisateur uuid);
CREATE TEMP TABLE mouvement_sac (id_sac_depart uuid, id_sac_arrivee uuid);
CREATE TRIGGER piege BEFORE DELETE ON pg_temp.mouvement_sac
    FOR EACH ROW EXECUTE FUNCTION pg_temp.declencher_le_piege();

DO $$
DECLARE
    compte_piege_id UUID;
BEGIN
    INSERT INTO public.utilisateur (email_utilisateur, mot_de_passe_hash, email_confirme)
    VALUES ('test-piege-temporaire@exemple.test', 'empreinte', TRUE)
    RETURNING id_utilisateur INTO compte_piege_id;
    INSERT INTO pg_temp.sac VALUES ('00000000-0000-0000-0000-0000000000f1', compte_piege_id);
    INSERT INTO pg_temp.mouvement_sac VALUES ('00000000-0000-0000-0000-0000000000f1', NULL);

    PERFORM public.fn_effacer_vieux_evenements();
    DELETE FROM public.utilisateur WHERE id_utilisateur = compte_piege_id;

    ASSERT NOT EXISTS (SELECT 1 FROM pg_temp.pieges_declenches),
        'ÉCHEC : une table temporaire a pris la place d''une vraie table, et son déclencheur a tourné avec les droits de '
        || (SELECT droits_utilises FROM pg_temp.pieges_declenches LIMIT 1);
    RAISE NOTICE 'OK : dans les fonctions SECURITY DEFINER, une table temporaire ne prend pas la place d''une vraie table';
END;
$$;

-- Les déclencheurs tournent avec les droits de l'application : une table temporaire à leurs noms ne doit ni contourner le
-- refus de désactiver une alerte de sécurité (type_alerte), ni détourner l'effacement des mouvements d'un sac supprimé
-- (mouvement_sac, déjà piégée ci-dessus).
DISCARD PLANS;
CREATE TEMP TABLE type_alerte (code_type_alerte VARCHAR(30), est_desactivable BOOLEAN);
INSERT INTO pg_temp.type_alerte VALUES ('nouvel_appareil', TRUE);
DO $$
DECLARE
    compte_id uuid;
    sac_id uuid;
BEGIN
    INSERT INTO public.utilisateur (email_utilisateur, mot_de_passe_hash)
    VALUES ('test-declencheurs-temporaires@exemple.test', 'empreinte')
    RETURNING id_utilisateur INTO compte_id;

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO public.parametrer (id_utilisateur, code_type_alerte, alerte_activee)
                    VALUES (%L, 'nouvel_appareil', FALSE)$sql$, compte_id),
        'P0001', 'une table temporaire type_alerte ne permet pas de désactiver une alerte de sécurité');

    INSERT INTO public.sac (nom_sac, id_utilisateur) VALUES ('Piège', compte_id) RETURNING id_sac INTO sac_id;
    INSERT INTO public.mouvement_sac (montant_mouvement, id_sac_arrivee) VALUES (500, sac_id);
    DELETE FROM public.sac WHERE id_sac = sac_id;
    ASSERT NOT EXISTS (SELECT 1 FROM public.mouvement_sac WHERE id_sac_arrivee = sac_id)
        AND NOT EXISTS (SELECT 1 FROM pg_temp.pieges_declenches),
        'ÉCHEC : une table temporaire mouvement_sac a détourné l''effacement des mouvements du sac supprimé';
    RAISE NOTICE 'OK : une table temporaire mouvement_sac ne détourne pas l''effacement des mouvements d''un sac supprimé';
END;
$$;

DROP TABLE pg_temp.evenement_securite, pg_temp.sac, pg_temp.mouvement_sac, pg_temp.pieges_declenches, pg_temp.type_alerte;


-- 29. GR Auth et SS §2 : les e-mails de l'inscription passent par la file (migration 003). Le lien qui confirme l'adresse et
--     l'avis au propriétaire d'une adresse déjà confirmée visent un compte, et partent à son adresse : ni adresse, ni adresse IP.
--     Le compte effacé emporte sa demande.
DO $$
DECLARE
    compte_id uuid;
BEGIN
    INSERT INTO utilisateur (email_utilisateur, mot_de_passe_hash)
    VALUES ('test-inscription-file@exemple.test', 'empreinte')
    RETURNING id_utilisateur INTO compte_id;

    INSERT INTO demande_email (type_demande_email, id_utilisateur)
    VALUES ('lien_inscription', compte_id), ('avis_inscription', compte_id);
    RAISE NOTICE 'OK : le lien et l''avis de l''inscription entrent dans la file pour un compte';

    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_email (type_demande_email) VALUES ('lien_inscription')$sql$,
        '23514', 'le lien de l''inscription vise un compte');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        $sql$INSERT INTO demande_email (type_demande_email) VALUES ('avis_inscription')$sql$,
        '23514', 'l''avis de l''inscription vise un compte');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO demande_email (type_demande_email, id_utilisateur, adresse_email_demande)
                    VALUES ('lien_inscription', %L, 'autre-adresse@exemple.test')$sql$, compte_id),
        '23514', 'le lien de l''inscription part à l''adresse du compte, sans en garder une autre');
    PERFORM pg_temp.verifier_que_la_base_refuse_cette_instruction(
        format($sql$INSERT INTO demande_email (type_demande_email, id_utilisateur, adresse_ip_demande)
                    VALUES ('avis_inscription', %L, '203.0.113.7')$sql$, compte_id),
        '23514', 'l''avis de l''inscription ne garde aucune adresse IP');

    DELETE FROM utilisateur WHERE id_utilisateur = compte_id;
    ASSERT NOT EXISTS (SELECT 1 FROM demande_email WHERE id_utilisateur = compte_id),
        'ÉCHEC : les e-mails de l''inscription devaient partir avec le compte effacé';
    RAISE NOTICE 'OK : le compte effacé emporte les e-mails de son inscription';
END;
$$;

\echo
\echo 'Tous les tests sont passés. La transaction est annulée : la base reste vide.'
ROLLBACK;
