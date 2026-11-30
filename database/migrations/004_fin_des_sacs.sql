-- Migration 004 : la fin des sacs (étape A1 du 30 novembre 2026), sur une base à la migration 003. Le même schéma s'écrit
-- dans le script du MPD (database/001_create_walletflow_schema.sql) : database/tests/test-migrations.sh prouve qu'une base
-- migrée et une base neuve ont exactement le même schéma.
--
-- 1. Les stratégies d'économies remplacent les suggestions qui plaçaient de l'argent dans un sac : la règle « argent
--    disponible » disparaît avec ses stratégies, chaque stratégie garde la référence de son mois évalué, et ce qu'une stratégie
--    acceptée fait économiser se mesure dans sa propre table.
-- 2. Les sacs disparaissent, avec l'accord du 30 novembre 2026 pour ces suppressions : l'alerte d'objectif et ses réglages,
--    la colonne de l'alerte qui visait un sac, les mouvements, les sacs et leur déclencheur. Le verrou des sacs devient celui
--    des stratégies, qui garde les réponses et le calcul du mois un par un.

-- 1. Stratégies d'économies

DELETE FROM suggestion WHERE regle_suggestion = 'argent_disponible';
ALTER TABLE suggestion DROP CONSTRAINT ck_suggestion_regle;
ALTER TABLE suggestion ADD CONSTRAINT ck_suggestion_regle CHECK (regle_suggestion IN ('depassement_categorie', 'epargne_insuffisante'));
ALTER TABLE suggestion ADD COLUMN montant_reference BIGINT;
ALTER TABLE suggestion ADD CONSTRAINT ck_suggestion_reference CHECK (
    montant_reference IS NULL OR regle_suggestion <> 'depassement_categorie' OR montant_reference >= economie_mensuelle);

CREATE TABLE economie_realisee (
    id_suggestion    UUID    NOT NULL
        REFERENCES suggestion (id_suggestion) ON DELETE CASCADE,
    mois_economie    DATE    NOT NULL,
    montant_economie INTEGER NOT NULL,
    PRIMARY KEY (id_suggestion, mois_economie),
    CONSTRAINT ck_economie_mois CHECK (EXTRACT(DAY FROM mois_economie) = 1),
    CONSTRAINT ck_economie_montant CHECK (montant_economie BETWEEN 0 AND 1000000000)
);

UPDATE type_alerte SET libelle_type_alerte = 'Nouvelle stratégie d''économies' WHERE code_type_alerte = 'nouvelle_suggestion';

-- 2. Fin des sacs

-- Les alertes d'objectif partent avec leurs e-mails en attente (ON DELETE CASCADE), puis les réglages de leur type, puis le type.
DELETE FROM alerte WHERE code_type_alerte = 'objectif_sac_atteint';
DELETE FROM parametrer WHERE code_type_alerte = 'objectif_sac_atteint';
DELETE FROM type_alerte WHERE code_type_alerte = 'objectif_sac_atteint';

-- La colonne qui visait un sac part avec son index et son unicité ; la contrainte du contenu est réécrite sans elle.
ALTER TABLE alerte DROP CONSTRAINT ck_alerte_contenu;
ALTER TABLE alerte DROP COLUMN id_sac;
ALTER TABLE alerte ADD CONSTRAINT ck_alerte_contenu CHECK (
        (code_type_alerte = 'budget_atteint'
            AND id_categorie IS NOT NULL AND mois_alerte IS NOT NULL AND seuil_alerte IS NOT NULL
            AND id_connexion IS NULL)
        OR (code_type_alerte = 'nouvelle_suggestion'
            AND mois_alerte IS NOT NULL
            AND id_categorie IS NULL AND seuil_alerte IS NULL AND id_connexion IS NULL)
        OR (code_type_alerte = 'autorisation_bancaire'
            AND id_connexion IS NOT NULL
            AND id_categorie IS NULL AND mois_alerte IS NULL AND seuil_alerte IS NULL));

ALTER TABLE verrou_utilisateur DROP CONSTRAINT ck_verrou_domaine;
UPDATE verrou_utilisateur SET domaine_verrou = 'strategies' WHERE domaine_verrou = 'sacs';
ALTER TABLE verrou_utilisateur ADD CONSTRAINT ck_verrou_domaine CHECK (domaine_verrou IN ('strategies', 'support'));

DROP TABLE mouvement_sac;
DROP TABLE sac;
DROP FUNCTION fn_sac_avant_suppression();

-- L'effacement d'un compte n'a plus de mouvements à retirer avant ses sacs.
CREATE OR REPLACE FUNCTION fn_utilisateur_avant_suppression() RETURNS trigger LANGUAGE plpgsql
    SECURITY DEFINER SET search_path = public, pg_temp AS $$
BEGIN
    UPDATE public.evenement_securite
    SET adresse_ip_evenement = NULL
    WHERE id_utilisateur = OLD.id_utilisateur;

    RETURN OLD;
END;
$$;

-- 3. Droits de l'application

GRANT SELECT, INSERT, UPDATE, DELETE ON economie_realisee TO walletflow_app;
