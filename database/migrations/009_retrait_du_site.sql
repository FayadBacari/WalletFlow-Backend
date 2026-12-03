-- Migration 009 : retrait de l'authentification du site (étape B6, retraits accordés le 2 décembre 2026), sur une base à la
-- migration 008. Keycloak inscrit, connecte, récupère, débloque et garde la double authentification : la base ne garde plus
-- de mot de passe, de secret, de code de secours, de session ni de compteur d'essais. Le même schéma s'écrit dans le script du
-- MPD (database/001_create_walletflow_schema.sql) : database/tests/test-migrations.sh prouve qu'une base migrée et une base
-- neuve ont exactement le même schéma.
--
-- Elle refuse de passer tant qu'un compte du site n'est pas relié à Keycloak : son mot de passe disparaîtrait, et il ne
-- pourrait plus se connecter. Les liens et les e-mails en attente des types du site ne serviraient plus : ils partent d'abord,
-- pour que les nouvelles contraintes des types puissent s'écrire.

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM public.utilisateur WHERE sujet_keycloak IS NULL) THEN
        RAISE EXCEPTION 'Des comptes du site ne sont pas reliés à Keycloak : relie-les avant cette migration.';
    END IF;
END;
$$;

DELETE FROM demande_email
WHERE type_demande_email IN ('recuperation_mdp', 'deblocage', 'changement_email', 'changement_mdp', 'lien_inscription', 'avis_inscription');

DELETE FROM jeton WHERE type_jeton <> 'desactivation_double_auth';

-- 1. Les tables du site : codes de secours, sessions, connexions qui attendent leur code, secrets qui attendent leur activation.

DROP TABLE code_secours, session, connexion_attente, secret_attente;

-- 2. Le compte : plus de mot de passe, de confirmation, de double authentification ni de blocage. Chaque profil est relié à
-- Keycloak. L'adresse n'est que la copie de celle de Keycloak (D9) : l'index qui la rendait unique pour un compte du site part.

DROP INDEX ux_utilisateur_email_site;

ALTER TABLE utilisateur
    DROP CONSTRAINT ck_utilisateur_totp,
    DROP CONSTRAINT ck_utilisateur_tentatives,
    DROP CONSTRAINT ck_utilisateur_blocages,
    DROP CONSTRAINT ck_utilisateur_pas_totp,
    DROP CONSTRAINT ck_utilisateur_mot_de_passe,
    DROP CONSTRAINT ck_utilisateur_identite,
    DROP CONSTRAINT ck_utilisateur_sujet_confirme,
    DROP COLUMN mot_de_passe_hash,
    DROP COLUMN email_confirme,
    DROP COLUMN double_auth_activee,
    DROP COLUMN secret_totp_chiffre,
    DROP COLUMN nb_tentatives_echouees,
    DROP COLUMN nb_blocages,
    DROP COLUMN date_fin_blocage,
    DROP COLUMN dernier_pas_totp,
    ALTER COLUMN sujet_keycloak SET NOT NULL;

-- 3. Les liens : seul reste celui du support, qui désactive la double authentification.

ALTER TABLE jeton
    DROP CONSTRAINT ck_jeton_type,
    DROP CONSTRAINT ck_jeton_nouvel_email,
    DROP CONSTRAINT ck_jeton_nouvel_email_minuscules,
    DROP CONSTRAINT ck_jeton_essais_type,
    DROP COLUMN nouvel_email,
    ADD CONSTRAINT ck_jeton_type CHECK (type_jeton IN ('desactivation_double_auth')),
    ADD CONSTRAINT ck_jeton_essais_type CHECK (nb_essais_jeton = 0 OR type_jeton IN ('desactivation_double_auth'));

-- 4. La file d'e-mails : plus de récupération, de déblocage, de changement d'adresse ou de mot de passe, ni d'inscription.
-- Seule la récupération gardait une adresse IP.

ALTER TABLE demande_email
    DROP CONSTRAINT ck_demande_email_type,
    DROP CONSTRAINT ck_demande_email_compte,
    DROP CONSTRAINT ck_demande_email_adresse,
    DROP CONSTRAINT ck_demande_email_ip,
    DROP COLUMN adresse_ip_demande,
    ADD CONSTRAINT ck_demande_email_type CHECK (type_demande_email IN (
        'avis_ancienne_adresse', 'nouvel_appareil', 'desactivation_double_auth', 'utilisation_code_secours',
        'lien_double_auth', 'reponse_support', 'alerte', 'demande_suppression', 'annulation_suppression',
        'effacement_compte')),
    ADD CONSTRAINT ck_demande_email_compte CHECK (
        (type_demande_email IN ('reponse_support', 'effacement_compte')) = (id_utilisateur IS NULL)),
    ADD CONSTRAINT ck_demande_email_adresse CHECK (
        (type_demande_email IN ('avis_ancienne_adresse', 'effacement_compte')) = (adresse_email_demande IS NOT NULL));

-- 5. fn_changer_role lisait la confirmation de l'adresse : chaque profil a maintenant une adresse confirmée par Keycloak. Elle
-- refuse toujours une adresse que portent plusieurs profils (migration 008). La fonction est remplacée, avec ses droits.

CREATE OR REPLACE FUNCTION fn_changer_role(adresse VARCHAR, nouveau_role VARCHAR) RETURNS void LANGUAGE plpgsql
    SET search_path = public, pg_temp AS $$
DECLARE
    compte      UUID;
    role_actuel VARCHAR;
BEGIN
    BEGIN
        SELECT id_utilisateur, role_utilisateur INTO STRICT compte, role_actuel
        FROM public.utilisateur
        WHERE email_utilisateur = lower(adresse)
        FOR UPDATE;
    EXCEPTION
        WHEN NO_DATA_FOUND THEN
            RAISE EXCEPTION 'Aucun compte n''utilise l''adresse %', adresse;
        WHEN TOO_MANY_ROWS THEN
            RAISE EXCEPTION 'Plusieurs comptes utilisent l''adresse % : aucun rôle ne change. Une adresse changée chez Keycloak se recopie au plus tard la nuit suivante.', adresse;
    END;

    IF role_actuel = nouveau_role THEN
        RAISE EXCEPTION 'Ce compte a déjà le rôle %', nouveau_role;
    END IF;

    UPDATE public.utilisateur SET role_utilisateur = nouveau_role WHERE id_utilisateur = compte;

    INSERT INTO public.evenement_securite (type_evenement, resultat_evenement, id_utilisateur)
    VALUES ('changement_role', 'succes', compte);
END;
$$;
