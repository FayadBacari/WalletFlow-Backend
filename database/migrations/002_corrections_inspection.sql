-- Migration 002 : les corrections de l'inspection du 22 novembre 2026, sur une base à la migration 001.
-- Le même schéma s'écrit dans le script du MPD (database/001_create_walletflow_schema.sql) : database/tests/test-migrations.sh
-- prouve qu'une base migrée et une base neuve ont exactement le même schéma.
--
-- 1. Les déclencheurs et fn_changer_role cherchent les tables temporaires en dernier, et nomment le schéma de chaque table :
--    une table temporaire du rôle de l'application ne prend plus la place d'une vraie table.
-- 2. Contraintes ajoutées : empreinte du mot de passe jamais vide, date de réponse d'une suggestion seulement après sa
--    réponse, adresse IP d'une demande d'e-mail seulement pour une récupération, essais comptés sur les liens de confirmation
--    et de changement d'adresse, acceptation des CGU.
-- 3. Une règle de classement appartient à l'utilisateur de sa catégorie : un seul libellé par utilisateur.
-- 4. Ce que l'API gardait en mémoire passe en base, pour que plusieurs instances tournent ensemble : connexions qui attendent
--    leur code, secrets d'activation, autorisations bancaires commencées, essais comptés par les limites, dernière mise à jour
--    en arrière-plan de chaque connexion. Des verrous par domaine remplacent la réécriture de la ligne de l'utilisateur.

-- 1. Déclencheurs et fonctions

CREATE OR REPLACE FUNCTION fn_sac_avant_suppression() RETURNS trigger LANGUAGE plpgsql
    SET search_path = public, pg_temp AS $$
BEGIN
    DELETE FROM public.mouvement_sac
    WHERE (id_sac_depart = OLD.id_sac AND id_sac_arrivee IS NULL)
       OR (id_sac_arrivee = OLD.id_sac AND id_sac_depart IS NULL);
    RETURN OLD;
END;
$$;

CREATE OR REPLACE FUNCTION fn_parametrer_controle() RETURNS trigger LANGUAGE plpgsql
    SET search_path = public, pg_temp AS $$
BEGIN
    IF NOT NEW.alerte_activee AND EXISTS (
        SELECT 1 FROM public.type_alerte
        WHERE code_type_alerte = NEW.code_type_alerte AND NOT est_desactivable
    ) THEN
        RAISE EXCEPTION 'L''alerte % ne peut pas être désactivée', NEW.code_type_alerte;
    END IF;
    RETURN NEW;
END;
$$;

CREATE OR REPLACE FUNCTION fn_changer_role(adresse VARCHAR, nouveau_role VARCHAR) RETURNS void LANGUAGE plpgsql
    SET search_path = public, pg_temp AS $$
DECLARE
    compte      UUID;
    role_actuel VARCHAR;
BEGIN
    SELECT id_utilisateur, role_utilisateur INTO compte, role_actuel
    FROM public.utilisateur
    WHERE email_utilisateur = lower(adresse) AND email_confirme
    FOR UPDATE;

    IF compte IS NULL THEN
        RAISE EXCEPTION 'Aucun compte confirmé n''utilise l''adresse %', adresse;
    END IF;

    IF role_actuel = nouveau_role THEN
        RAISE EXCEPTION 'Ce compte a déjà le rôle %', nouveau_role;
    END IF;

    UPDATE public.utilisateur SET role_utilisateur = nouveau_role WHERE id_utilisateur = compte;

    INSERT INTO public.evenement_securite (type_evenement, resultat_evenement, id_utilisateur)
    VALUES ('changement_role', 'succes', compte);
END;
$$;

-- 2. Contraintes

ALTER TABLE utilisateur
    ADD COLUMN version_cgu_acceptee VARCHAR(20),
    ADD COLUMN date_acceptation_cgu TIMESTAMPTZ,
    ADD CONSTRAINT ck_utilisateur_mot_de_passe CHECK (char_length(mot_de_passe_hash) >= 1),
    ADD CONSTRAINT ck_utilisateur_version_cgu CHECK (char_length(version_cgu_acceptee) >= 1),
    ADD CONSTRAINT ck_utilisateur_cgu CHECK ((version_cgu_acceptee IS NULL) = (date_acceptation_cgu IS NULL));

ALTER TABLE jeton DROP CONSTRAINT ck_jeton_essais_type;
ALTER TABLE jeton ADD CONSTRAINT ck_jeton_essais_type CHECK (
    nb_essais_jeton = 0 OR type_jeton IN ('confirmation_inscription', 'changement_email', 'desactivation_double_auth'));

ALTER TABLE suggestion ADD CONSTRAINT ck_suggestion_date_statut CHECK (
    (statut_suggestion = 'proposee') = (date_statut_suggestion IS NULL));

UPDATE demande_email SET adresse_ip_demande = NULL WHERE type_demande_email <> 'recuperation_mdp';
ALTER TABLE demande_email ADD CONSTRAINT ck_demande_email_ip CHECK (
    adresse_ip_demande IS NULL OR type_demande_email = 'recuperation_mdp');

-- 3. Règles de classement

ALTER TABLE categorie ADD CONSTRAINT ux_categorie_utilisateur UNIQUE (id_categorie, id_utilisateur);

ALTER TABLE regle_classement ADD COLUMN id_utilisateur UUID;
UPDATE regle_classement r SET id_utilisateur = c.id_utilisateur FROM categorie c WHERE c.id_categorie = r.id_categorie;
ALTER TABLE regle_classement ALTER COLUMN id_utilisateur SET NOT NULL;
ALTER TABLE regle_classement DROP CONSTRAINT regle_classement_id_categorie_fkey;
ALTER TABLE regle_classement ADD CONSTRAINT fk_regle_categorie FOREIGN KEY (id_categorie, id_utilisateur)
    REFERENCES categorie (id_categorie, id_utilisateur) ON DELETE CASCADE;
CREATE UNIQUE INDEX ux_regle_libelle ON regle_classement (id_utilisateur, libelle_regle);

-- 4. Ce qui attend, ce qui est compté, et les verrous

ALTER TABLE connexion_bancaire
    ADD COLUMN date_mise_a_jour_fond TIMESTAMPTZ,
    ADD CONSTRAINT ux_connexion_utilisateur UNIQUE (id_connexion, id_utilisateur);

CREATE TABLE connexion_attente (
    empreinte_jeton_attente CHAR(64)    PRIMARY KEY,
    empreinte_mdp_verifie   CHAR(64)    NOT NULL,
    nb_codes_essayes        SMALLINT    NOT NULL DEFAULT 0,
    date_expiration_attente TIMESTAMPTZ NOT NULL,
    id_utilisateur          UUID        NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    CONSTRAINT ck_connexion_attente_codes CHECK (nb_codes_essayes BETWEEN 0 AND 5)
);

CREATE TABLE secret_attente (
    id_utilisateur         UUID         PRIMARY KEY
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    secret_chiffre_attente VARCHAR(255) NOT NULL,
    date_expiration_secret TIMESTAMPTZ  NOT NULL
);

CREATE TABLE autorisation_attente (
    empreinte_state         CHAR(64)     PRIMARY KEY,
    nom_banque_attente      VARCHAR(100) NOT NULL,
    date_debut_attente      TIMESTAMPTZ  NOT NULL,
    date_expiration_state   TIMESTAMPTZ  NOT NULL,
    id_connexion_renouvelee UUID,
    id_utilisateur          UUID         NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    CONSTRAINT fk_autorisation_connexion FOREIGN KEY (id_connexion_renouvelee, id_utilisateur)
        REFERENCES connexion_bancaire (id_connexion, id_utilisateur) ON DELETE CASCADE,
    CONSTRAINT ck_autorisation_banque CHECK (char_length(nom_banque_attente) >= 1),
    CONSTRAINT ck_autorisation_dates CHECK (date_debut_attente < date_expiration_state)
);

CREATE TABLE essai_limite (
    id_essai   BIGINT      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    cle_limite CHAR(64)    NOT NULL,
    date_essai TIMESTAMPTZ NOT NULL
);

CREATE TABLE verrou_utilisateur (
    id_utilisateur UUID        NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    domaine_verrou VARCHAR(10) NOT NULL,
    version_verrou BIGINT      NOT NULL DEFAULT 0,
    PRIMARY KEY (id_utilisateur, domaine_verrou),
    CONSTRAINT ck_verrou_domaine CHECK (domaine_verrou IN ('sacs', 'support'))
);

CREATE INDEX ix_connexion_attente_utilisateur ON connexion_attente (id_utilisateur);
CREATE INDEX ix_connexion_attente_expiration ON connexion_attente (date_expiration_attente);
CREATE INDEX ix_secret_attente_expiration ON secret_attente (date_expiration_secret);
CREATE INDEX ix_autorisation_attente_utilisateur ON autorisation_attente (id_utilisateur);
CREATE INDEX ix_autorisation_attente_connexion ON autorisation_attente (id_connexion_renouvelee);
CREATE INDEX ix_autorisation_attente_expiration ON autorisation_attente (date_expiration_state);
CREATE INDEX ix_essai_limite_cle_date ON essai_limite (cle_limite, date_essai);
CREATE INDEX ix_essai_limite_date ON essai_limite (date_essai);

-- SS §6 : compte un essai pour cette clé, dans une fenêtre glissante, s'il en reste. Les essais d'une même clé passent un par
-- un (verrou consultatif de la transaction) : deux requêtes simultanées ne dépassent jamais la limite ensemble. Renvoie aussi,
-- pour un refus, le moment où un essai se libère. La clé est l'empreinte SHA-256 de la limite et de ce qu'elle compte (adresse
-- IP, adresse e-mail, utilisateur) : la table ne garde ni adresse IP ni adresse e-mail.
CREATE FUNCTION fn_compter_essai(cle CHAR(64), instant TIMESTAMPTZ, fenetre INTERVAL, limite INTEGER)
    RETURNS TABLE (accepte BOOLEAN, essai_libre TIMESTAMPTZ) LANGUAGE plpgsql
    SET search_path = public, pg_temp AS $$
DECLARE
    nombre      INTEGER;
    plus_ancien TIMESTAMPTZ;
BEGIN
    PERFORM pg_advisory_xact_lock(hashtextextended(cle, 0));

    SELECT count(*), min(date_essai) INTO nombre, plus_ancien
    FROM public.essai_limite
    WHERE cle_limite = cle AND date_essai > instant - fenetre;

    IF nombre >= limite THEN
        RETURN QUERY SELECT FALSE, plus_ancien + fenetre;
        RETURN;
    END IF;

    INSERT INTO public.essai_limite (cle_limite, date_essai) VALUES (cle, instant);
    RETURN QUERY SELECT TRUE, NULL::timestamptz;
END;
$$;

-- 5. Droits de l'application

GRANT INSERT (version_cgu_acceptee, date_acceptation_cgu), UPDATE (version_cgu_acceptee, date_acceptation_cgu)
    ON utilisateur TO walletflow_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON connexion_attente, secret_attente, autorisation_attente, verrou_utilisateur
    TO walletflow_app;
GRANT SELECT, INSERT, DELETE ON essai_limite TO walletflow_app;
REVOKE EXECUTE ON FUNCTION fn_compter_essai(CHAR, TIMESTAMPTZ, INTERVAL, INTEGER) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION fn_compter_essai(CHAR, TIMESTAMPTZ, INTERVAL, INTEGER) TO walletflow_app;
