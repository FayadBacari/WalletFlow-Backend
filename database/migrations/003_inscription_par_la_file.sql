-- Migration 003 : les e-mails de l'inscription passent par la file, comme tous les autres (inspection du 22 novembre 2026),
-- sur une base à la migration 002. Le même schéma s'écrit dans le script du MPD (database/001_create_walletflow_schema.sql) :
-- database/tests/test-migrations.sh prouve qu'une base migrée et une base neuve ont exactement le même schéma.
--
-- Deux types de demande s'ajoutent : le lien qui confirme l'adresse d'une inscription (lien_inscription), et l'avis au
-- propriétaire d'une adresse déjà confirmée (avis_inscription). Les deux visent un compte, sans adresse ni adresse IP : les
-- contraintes ck_demande_email_compte, ck_demande_email_adresse et ck_demande_email_ip les couvrent déjà telles quelles.

ALTER TABLE demande_email DROP CONSTRAINT ck_demande_email_type;
ALTER TABLE demande_email ADD CONSTRAINT ck_demande_email_type CHECK (type_demande_email IN (
    'recuperation_mdp', 'deblocage', 'changement_email', 'avis_ancienne_adresse',
    'nouvel_appareil', 'changement_mdp', 'desactivation_double_auth', 'utilisation_code_secours',
    'lien_double_auth', 'reponse_support', 'alerte', 'demande_suppression', 'annulation_suppression',
    'effacement_compte', 'lien_inscription', 'avis_inscription'));
