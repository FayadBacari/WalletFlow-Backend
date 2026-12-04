-- Migration 010 : le journal de sécurité note chaque passkey retirée par l'API (décisions du 4 décembre 2026), sur une base à la
-- migration 009. Le même schéma s'écrit dans le script du MPD (database/001_create_walletflow_schema.sql) :
-- database/tests/test-migrations.sh prouve qu'une base migrée et une base neuve ont exactement le même schéma.
--
-- Un type d'événement s'ajoute : retrait_passkey. Keycloak ne retire plus les passkeys lui-même (delete_credential est coupé :
-- il retirait aussi l'application d'authentification sans les codes de secours) ; l'API les retire par son compte de service, et
-- le note au journal (GR Auth, SS §11). La liste des types est une contrainte CHECK : elle se retire puis se recrée avec le
-- nouveau type (accord du 4 décembre 2026 pour ce DROP CONSTRAINT). Aucune ligne ne change.

ALTER TABLE evenement_securite DROP CONSTRAINT ck_evenement_type;
ALTER TABLE evenement_securite ADD CONSTRAINT ck_evenement_type CHECK (type_evenement IN (
    'connexion', 'blocage', 'deblocage', 'recuperation_mdp', 'changement_mdp',
    'changement_email', 'activation_double_auth', 'desactivation_double_auth', 'retrait_passkey',
    'connexion_banque', 'deconnexion_banque', 'export_donnees', 'demande_suppression', 'annulation_suppression',
    'action_admin', 'changement_role', 'acces_refuse'));
