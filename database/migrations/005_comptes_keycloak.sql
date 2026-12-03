-- Migration 005 : les comptes nés de Keycloak (étape B2 du 1er décembre 2026), sur une base à la migration 004. Le même schéma
-- s'écrit dans le script du MPD (database/001_create_walletflow_schema.sql) : database/tests/test-migrations.sh prouve qu'une
-- base migrée et une base neuve ont exactement le même schéma.
--
-- L'API accepte les jetons de Keycloak à côté de ses sessions. Un profil né d'un jeton garde l'identifiant (sub) de son compte
-- Keycloak, et n'a pas de mot de passe dans l'API : Keycloak le garde. Rien n'est retiré : les comptes de l'API restent
-- tels quels jusqu'au retrait de l'authentification maison.

ALTER TABLE utilisateur ALTER COLUMN mot_de_passe_hash DROP NOT NULL;
ALTER TABLE utilisateur ADD COLUMN sujet_keycloak UUID UNIQUE;
ALTER TABLE utilisateur ADD CONSTRAINT ck_utilisateur_identite CHECK (mot_de_passe_hash IS NOT NULL OR sujet_keycloak IS NOT NULL);
ALTER TABLE utilisateur ADD CONSTRAINT ck_utilisateur_sujet_confirme CHECK (sujet_keycloak IS NULL OR email_confirme);

-- L'API écrit l'identifiant Keycloak à la création du profil, et ne peut jamais le changer ensuite.
GRANT INSERT (sujet_keycloak) ON utilisateur TO walletflow_app;
