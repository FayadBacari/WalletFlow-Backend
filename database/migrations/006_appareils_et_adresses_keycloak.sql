-- Migration 006 : appareils et alertes de sécurité des comptes Keycloak (étape B4 du 1er décembre 2026), sur une base à la
-- migration 005. Le même schéma s'écrit dans le script du MPD (database/001_create_walletflow_schema.sql) :
-- database/tests/test-migrations.sh prouve qu'une base migrée et une base neuve ont exactement le même schéma.
--
-- L'adresse d'un profil Keycloak n'est qu'une copie de celle de Keycloak, mise à jour par le jeton et chaque nuit (décision D9).
-- Deux copies peuvent donc porter un moment la même adresse, quand deux comptes Keycloak l'échangent. La clé unique ne vaut plus
-- que pour les comptes du site, qui se connectent par leur adresse (accord du 1er décembre 2026 pour ce DROP CONSTRAINT).
-- Un index simple garde la recherche par adresse rapide pour tous les profils.
--
-- date_alerte_code_secours : la connexion par code de secours la plus récente déjà signalée à l'utilisateur. L'API lit les
-- connexions chez Keycloak, et n'envoie l'alerte que pour une connexion plus récente : deux passages, ou deux instances de
-- l'API, ne la signalent jamais deux fois.

ALTER TABLE utilisateur DROP CONSTRAINT utilisateur_email_utilisateur_key;
CREATE UNIQUE INDEX ux_utilisateur_email_site ON utilisateur (email_utilisateur) WHERE sujet_keycloak IS NULL;
CREATE INDEX ix_utilisateur_email ON utilisateur (email_utilisateur);

ALTER TABLE utilisateur ADD COLUMN date_alerte_code_secours TIMESTAMPTZ;
GRANT UPDATE (date_alerte_code_secours) ON utilisateur TO walletflow_app;
