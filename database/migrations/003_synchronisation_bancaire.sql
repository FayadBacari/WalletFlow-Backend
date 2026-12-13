-- Migration 003 : état technique de la synchronisation bancaire (ADR 0004).
-- Par compte :
--   curseur_transactions  : identifiant du dernier paiement comptabilisé lu ; la lecture suivante repart de là.
--   attente_plus_ancienne : plus petit identifiant des paiements encore en attente à la dernière lecture. Un
--                           paiement en attente qui devient comptabilisé sous le même identifiant est plus ancien
--                           que le curseur : la lecture suivante repart du plus petit des deux pour le relire.
-- Par connexion :
--   synchro_bail_jusqu_au : une synchronisation est en cours jusqu'à cette date. Elle prolonge son bail à chaque
--                           page lue ; un arrêt brutal le laisse expirer. Aucune transaction ne reste ouverte
--                           pendant les appels au fournisseur.
--   synchro_redemandee    : un signal est arrivé pendant la synchronisation ; elle repart une fois finie au lieu
--                           de perdre ce signal.
SET ROLE walletflow_proprietaire;

ALTER TABLE banking.compte
    ADD COLUMN curseur_transactions text CHECK (pg_catalog.length(curseur_transactions) BETWEEN 1 AND 64),
    ADD COLUMN attente_plus_ancienne text CHECK (pg_catalog.length(attente_plus_ancienne) BETWEEN 1 AND 64);

ALTER TABLE banking.connexion
    ADD COLUMN synchro_bail_jusqu_au timestamptz,
    ADD COLUMN synchro_redemandee boolean NOT NULL DEFAULT false;

GRANT UPDATE (curseur_transactions, attente_plus_ancienne) ON banking.compte TO walletflow_api;
GRANT UPDATE (synchro_bail_jusqu_au, synchro_redemandee) ON banking.connexion TO walletflow_api;

RESET ROLE;
