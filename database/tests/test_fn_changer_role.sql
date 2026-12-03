-- Tests de fn_changer_role (SS §8), lancés par database/tests/test-migrations.sh avec un compte administrateur de PostgreSQL :
-- le rôle de l'API ne peut pas lancer la fonction (section 19 de test_001_create_walletflow_schema.sql). Chaque test écrit ses
-- propres comptes, dans une base jetable.

-- Lance l'instruction, qui doit être refusée avec un message qui commence par ce texte ; sinon, le test échoue.
CREATE FUNCTION pg_temp.verifier_le_refus(instruction text, debut_du_message text, regle text) RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    BEGIN
        EXECUTE instruction;
    EXCEPTION WHEN raise_exception THEN
        IF SQLERRM LIKE debut_du_message || '%' THEN
            RAISE NOTICE 'OK : %', regle;
            RETURN;
        END IF;
        RAISE EXCEPTION 'ÉCHEC : % (message « % »)', regle, SQLERRM;
    END;
    RAISE EXCEPTION 'ÉCHEC : % (la fonction a accepté)', regle;
END;
$$;

-- 1. Un seul profil porte l'adresse : le rôle change, et le journal le note. Le même rôle une seconde fois, ou une adresse que
--    ne porte aucun profil, sont refusés.
DO $$
DECLARE
    compte UUID;
BEGIN
    INSERT INTO utilisateur (email_utilisateur, sujet_keycloak)
    VALUES ('role-seul@exemple.test', gen_random_uuid()) RETURNING id_utilisateur INTO compte;

    PERFORM fn_changer_role('Role-Seul@Exemple.test', 'administrateur');

    ASSERT (SELECT role_utilisateur FROM utilisateur WHERE id_utilisateur = compte) = 'administrateur',
        'ÉCHEC : le seul profil de l''adresse reçoit le rôle';
    ASSERT (SELECT count(*) FROM evenement_securite WHERE type_evenement = 'changement_role' AND id_utilisateur = compte) = 1,
        'ÉCHEC : le changement de rôle est noté une fois au journal';
    RAISE NOTICE 'OK : le seul profil de l''adresse reçoit le rôle, noté au journal';

    PERFORM pg_temp.verifier_le_refus($sql$SELECT fn_changer_role('role-seul@exemple.test', 'administrateur')$sql$,
        'Ce compte a déjà le rôle', 'un rôle que le compte a déjà est refusé');
    PERFORM pg_temp.verifier_le_refus($sql$SELECT fn_changer_role('role-inconnu@exemple.test', 'administrateur')$sql$,
        'Aucun compte', 'une adresse sans profil ne reçoit pas le rôle');
END;
$$;

-- 2. Deux profils Keycloak peuvent porter un moment la même copie d'adresse (D9). La fonction refuse alors, sans rien changer ni
--    rien noter, au lieu de prendre un compte au hasard.
DO $$
DECLARE
    journal_avant BIGINT := (SELECT count(*) FROM evenement_securite WHERE type_evenement = 'changement_role');
BEGIN
    INSERT INTO utilisateur (email_utilisateur, sujet_keycloak)
    VALUES ('role-double@exemple.test', gen_random_uuid()), ('role-double@exemple.test', gen_random_uuid());

    PERFORM pg_temp.verifier_le_refus($sql$SELECT fn_changer_role('role-double@exemple.test', 'administrateur')$sql$,
        'Plusieurs comptes', 'deux profils Keycloak de la même adresse : aucun ne reçoit le rôle');
    ASSERT NOT EXISTS (SELECT 1 FROM utilisateur WHERE email_utilisateur = 'role-double@exemple.test'
                       AND role_utilisateur <> 'utilisateur'),
        'ÉCHEC : un refus ne change aucun rôle';
    ASSERT (SELECT count(*) FROM evenement_securite WHERE type_evenement = 'changement_role') = journal_avant,
        'ÉCHEC : un refus ne note rien au journal';
    RAISE NOTICE 'OK : un refus ne change aucun rôle et ne note rien';
END;
$$;
