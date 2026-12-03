-- Migration 008 : fn_changer_role ne devine plus le compte (décision du 2 décembre 2026), sur une base à la migration 007. Le
-- même schéma s'écrit dans le script du MPD (database/001_create_walletflow_schema.sql) : database/tests/test-migrations.sh
-- prouve qu'une base migrée et une base neuve ont exactement le même schéma.
--
-- Depuis la migration 006, l'adresse n'est unique que pour les comptes du site : la copie de l'adresse d'un profil Keycloak
-- suit Keycloak (D9), et deux profils peuvent la porter un moment. La fonction prenait alors une ligne au hasard, et pouvait
-- donner le rôle d'administrateur à un autre compte que celui voulu. Elle refuse maintenant une adresse que portent plusieurs
-- comptes confirmés. La fonction est remplacée telle quelle, avec ses droits : rien n'est retiré.

CREATE OR REPLACE FUNCTION fn_changer_role(adresse VARCHAR, nouveau_role VARCHAR) RETURNS void LANGUAGE plpgsql
    SET search_path = public, pg_temp AS $$
DECLARE
    compte      UUID;
    role_actuel VARCHAR;
BEGIN
    BEGIN
        SELECT id_utilisateur, role_utilisateur INTO STRICT compte, role_actuel
        FROM public.utilisateur
        WHERE email_utilisateur = lower(adresse) AND email_confirme
        FOR UPDATE;
    EXCEPTION
        WHEN NO_DATA_FOUND THEN
            RAISE EXCEPTION 'Aucun compte confirmé n''utilise l''adresse %', adresse;
        WHEN TOO_MANY_ROWS THEN
            RAISE EXCEPTION 'Plusieurs comptes confirmés utilisent l''adresse % : aucun rôle ne change. Une adresse changée chez Keycloak se recopie au plus tard la nuit suivante.', adresse;
    END;

    IF role_actuel = nouveau_role THEN
        RAISE EXCEPTION 'Ce compte a déjà le rôle %', nouveau_role;
    END IF;

    UPDATE public.utilisateur SET role_utilisateur = nouveau_role WHERE id_utilisateur = compte;

    INSERT INTO public.evenement_securite (type_evenement, resultat_evenement, id_utilisateur)
    VALUES ('changement_role', 'succes', compte);
END;
$$;
