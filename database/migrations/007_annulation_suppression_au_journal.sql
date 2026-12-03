-- Migration 007 : le journal de sécurité note chaque suppression annulée par une connexion (décisions du 2 décembre 2026), sur
-- une base à la migration 006. Le même schéma s'écrit dans le script du MPD (database/001_create_walletflow_schema.sql) :
-- database/tests/test-migrations.sh prouve qu'une base migrée et une base neuve ont exactement le même schéma.
--
-- Un type d'événement s'ajoute : annulation_suppression, qu'une connexion par le site ou par un jeton de Keycloak écrit en
-- annulant une demande de suppression (GR Suppression, SS §11). La liste des types est une contrainte CHECK : elle se retire puis
-- se recrée avec le nouveau type (accord du 2 décembre 2026 pour ce DROP CONSTRAINT). Aucune ligne ne change.

ALTER TABLE evenement_securite DROP CONSTRAINT ck_evenement_type;
ALTER TABLE evenement_securite ADD CONSTRAINT ck_evenement_type CHECK (type_evenement IN (
    'connexion', 'blocage', 'deblocage', 'recuperation_mdp', 'changement_mdp',
    'changement_email', 'activation_double_auth', 'desactivation_double_auth',
    'connexion_banque', 'deconnexion_banque', 'export_donnees', 'demande_suppression', 'annulation_suppression',
    'action_admin', 'changement_role', 'acces_refuse'));
