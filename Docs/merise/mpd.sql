-- MPD (Modèle physique de données) — PostgreSQL 18
-- Script 001 : création du schéma de WalletFlow dans une base vide.
-- Chaque table cite les règles de gestion (Docs/gestion-rules.md) dont elle découle.
-- C'est aussi la migration 001 appliquée par l'outil WalletFlow.Database, qui l'exécute dans une seule
-- transaction avec son inscription au journal des migrations.
-- Lancement manuel : psql -v ON_ERROR_STOP=1 --single-transaction -d <base> -f mpd.sql (avec un rôle qui
-- a l'attribut CREATEROLE, comme l'administrateur d'un PostgreSQL managé, ou un superutilisateur).

-- ---------------------------------------------------------------------------------------------------
-- Rôles (ADR 0002). Aucun n'a de mot de passe ici : l'ouverture de session (LOGIN + mot de passe)
-- se fait au déploiement, jamais dans ce script.
--   walletflow_proprietaire : possède les objets, sert aux scripts de schéma, jamais à l'application.
--   walletflow_api          : rôle de l'application, soumis à la Row Level Security.
--   walletflow_systeme      : traitements qui parcourent tous les utilisateurs (planification,
--                             purges), soumis lui aussi à la Row Level Security : ses politiques et ses
--                             droits par colonne le limitent à ces traitements.
-- Aucun rôle n'a d'attribut réservé aux superutilisateurs : le script tourne aussi sur un PostgreSQL managé.
-- ---------------------------------------------------------------------------------------------------
DO $$
DECLARE
    nom text;
BEGIN
    FOREACH nom IN ARRAY ARRAY['walletflow_proprietaire', 'walletflow_api', 'walletflow_systeme'] LOOP
        IF NOT EXISTS (SELECT FROM pg_catalog.pg_roles WHERE rolname = nom) THEN
            EXECUTE pg_catalog.format('CREATE ROLE %I NOLOGIN', nom);
        END IF;
        -- Un rôle créé ici n'a aucun de ces attributs. Un rôle plus ancien qui en aurait un les perd ; seul un
        -- superutilisateur peut les retirer, et le script échoue plutôt que de garder un rôle trop puissant.
        IF EXISTS (SELECT FROM pg_catalog.pg_roles
                   WHERE rolname = nom
                     AND (rolsuper OR rolcreatedb OR rolcreaterole OR rolbypassrls OR rolreplication)) THEN
            EXECUTE pg_catalog.format('ALTER ROLE %I NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS NOREPLICATION', nom);
        END IF;
    END LOOP;

    -- Le rôle qui applique les migrations doit pouvoir endosser le propriétaire : depuis PostgreSQL 16, le
    -- créateur d'un rôle n'en reçoit que l'option ADMIN.
    IF NOT pg_catalog.pg_has_role(CURRENT_USER, 'walletflow_proprietaire', 'SET') THEN
        EXECUTE pg_catalog.format('GRANT walletflow_proprietaire TO %I WITH INHERIT FALSE, SET TRUE', CURRENT_USER);
    END IF;
END
$$;

-- ---------------------------------------------------------------------------------------------------
-- Schémas : un par module (ADR 0001, ADR 0002), plus « commun » pour les fonctions partagées.
-- ---------------------------------------------------------------------------------------------------
CREATE SCHEMA commun AUTHORIZATION walletflow_proprietaire;
CREATE SCHEMA users AUTHORIZATION walletflow_proprietaire;
CREATE SCHEMA banking AUTHORIZATION walletflow_proprietaire;
CREATE SCHEMA ledger AUTHORIZATION walletflow_proprietaire;
CREATE SCHEMA subscriptions AUTHORIZATION walletflow_proprietaire;
CREATE SCHEMA notifications AUTHORIZATION walletflow_proprietaire;

SET ROLE walletflow_proprietaire;

-- Utilisateur courant de la transaction, posé par l'application avec set_config(..., true) après
-- validation du jeton Keycloak. Absent ou vide : NULL, donc aucune ligne visible (refus par défaut).
CREATE FUNCTION commun.utilisateur_courant() RETURNS uuid
    LANGUAGE sql STABLE PARALLEL SAFE
    RETURN NULLIF(pg_catalog.current_setting('app.utilisateur_id', true), '')::uuid;

-- Identifiant Keycloak (sub) de la transaction : sert seulement à retrouver ou créer l'utilisateur.
CREATE FUNCTION commun.sub_courant() RETURNS text
    LANGUAGE sql STABLE PARALLEL SAFE
    RETURN NULLIF(pg_catalog.current_setting('app.sub_keycloak', true), '');

-- ===================================================================================================
-- Module Users
-- ===================================================================================================

-- RG-USR-01, RG-USR-05, RG-USR-06, RG-ALE-08, RG-RGPD-02, RG-RGPD-04
CREATE TABLE users.utilisateur (
    id_utilisateur          uuid        PRIMARY KEY,
    sub_keycloak            text        NOT NULL UNIQUE
                                        CHECK (pg_catalog.length(sub_keycloak) BETWEEN 1 AND 255),
    email                   text        NOT NULL
                                        CHECK (pg_catalog.length(email) BETWEEN 3 AND 320
                                               AND pg_catalog.strpos(email, '@') > 1),
    version_cgu             text        CHECK (pg_catalog.length(version_cgu) BETWEEN 1 AND 20),
    cgu_acceptees_le        timestamptz,
    alertes_email           boolean     NOT NULL DEFAULT true,
    cree_le                 timestamptz NOT NULL,
    derniere_connexion_le   timestamptz NOT NULL,
    inactivite_signalee_le  timestamptz,
    suppression_demandee_le timestamptz,
    CONSTRAINT utilisateur_cgu_completes CHECK ((version_cgu IS NULL) = (cgu_acceptees_le IS NULL)),
    CONSTRAINT utilisateur_connexion_apres_creation CHECK (derniere_connexion_le >= cree_le)
);

-- ===================================================================================================
-- Module Banking
-- ===================================================================================================

-- RG-CNX-02 : le fournisseur bancaire ne reçoit que l'identifiant externe opaque.
CREATE TABLE banking.client_bancaire (
    id_utilisateur          uuid        PRIMARY KEY,
    identifiant_fournisseur text        NOT NULL UNIQUE
                                        CHECK (pg_catalog.length(identifiant_fournisseur) BETWEEN 1 AND 64),
    identifiant_externe     uuid        NOT NULL UNIQUE,
    cree_le                 timestamptz NOT NULL
);

-- RG-CNX-03, RG-CNX-05, RG-CNX-06, RG-CNX-07, RG-SYN-02, RG-SYN-03, RG-SYN-08, RG-ALE-03
-- tentative_doublon_le : dernière connexion refusée parce que la banque était déjà connectée (RG-CNX-05),
-- pour proposer à l'utilisateur de renouveler celle-ci.
CREATE TABLE banking.connexion (
    id_connexion              uuid        PRIMARY KEY,
    id_utilisateur            uuid        NOT NULL
                                          REFERENCES banking.client_bancaire (id_utilisateur),
    identifiant_fournisseur   text        NOT NULL UNIQUE
                                          CHECK (pg_catalog.length(identifiant_fournisseur) BETWEEN 1 AND 64),
    code_banque               text        NOT NULL CHECK (pg_catalog.length(code_banque) BETWEEN 1 AND 100),
    nom_banque                text        NOT NULL CHECK (pg_catalog.length(nom_banque) BETWEEN 1 AND 200),
    etat                      text        NOT NULL
                                          CHECK (etat IN ('active', 'consentement_expire', 'en_erreur')),
    fin_consentement          timestamptz NOT NULL,
    premier_import_fini_le    timestamptz,
    derniere_synchro_le       timestamptz,
    echecs_depuis             timestamptz,
    actualisation_possible_le timestamptz,
    tentative_doublon_le      timestamptz,
    cree_le                   timestamptz NOT NULL,
    CONSTRAINT connexion_une_par_banque UNIQUE (id_utilisateur, code_banque),
    CONSTRAINT connexion_proprietaire UNIQUE (id_connexion, id_utilisateur)
);

-- RG-CNX-10, RG-CNX-11
CREATE TABLE banking.compte (
    id_compte               uuid        PRIMARY KEY,
    id_connexion            uuid        NOT NULL,
    id_utilisateur          uuid        NOT NULL,
    identifiant_fournisseur text        NOT NULL
                                        CHECK (pg_catalog.length(identifiant_fournisseur) BETWEEN 1 AND 64),
    nom                     text        NOT NULL CHECK (pg_catalog.length(nom) BETWEEN 1 AND 200),
    type                    text        NOT NULL
                                        CHECK (type IN ('courant', 'epargne', 'carte', 'credit', 'autre')),
    devise                  char(3)     NOT NULL CHECK (devise ~ '^[A-Z]{3}$'),
    clos                    boolean     NOT NULL DEFAULT false,
    cree_le                 timestamptz NOT NULL,
    CONSTRAINT compte_unique_par_connexion UNIQUE (id_connexion, identifiant_fournisseur),
    CONSTRAINT compte_connexion FOREIGN KEY (id_connexion, id_utilisateur)
        REFERENCES banking.connexion (id_connexion, id_utilisateur) ON DELETE CASCADE
);

CREATE INDEX compte_utilisateur ON banking.compte (id_utilisateur);

-- ===================================================================================================
-- Module Ledger
-- ===================================================================================================

-- RG-CAT-04 : comparaison des noms sans tenir compte des majuscules ni des accents.
CREATE COLLATION ledger.insensible (provider = icu, locale = 'und-u-ks-level1', deterministic = false);

-- RG-CAT-01 à RG-CAT-08
CREATE TABLE ledger.categorie (
    id_categorie   uuid        PRIMARY KEY,
    id_utilisateur uuid,
    id_parent      uuid        REFERENCES ledger.categorie (id_categorie),
    code_systeme   text        UNIQUE CHECK (code_systeme ~ '^[a-z_]{1,40}$'),
    nom            varchar(40) COLLATE ledger.insensible NOT NULL
                               CHECK (pg_catalog.length(nom) >= 1
                                      AND nom = pg_catalog.btrim(nom)
                                      AND pg_catalog.btrim(nom) <> ''),
    couleur        char(7)     NOT NULL,
    cree_le        timestamptz NOT NULL,
    CONSTRAINT categorie_couleur_palette CHECK (couleur IN (
        '#E53935', '#D81B60', '#8E24AA', '#5E35B1', '#3949AB', '#1E88E5', '#039BE5', '#00ACC1',
        '#00897B', '#43A047', '#7CB342', '#C0CA33', '#FDD835', '#FFB300', '#FB8C00', '#F4511E',
        '#6D4C41', '#757575', '#546E7A', '#263238')),
    CONSTRAINT categorie_systeme_ou_utilisateur CHECK ((id_utilisateur IS NULL) = (code_systeme IS NOT NULL)),
    CONSTRAINT categorie_systeme_sans_parent CHECK (id_utilisateur IS NOT NULL OR id_parent IS NULL),
    CONSTRAINT categorie_pas_son_propre_parent CHECK (id_parent IS DISTINCT FROM id_categorie),
    CONSTRAINT categorie_nom_unique UNIQUE NULLS NOT DISTINCT (id_utilisateur, id_parent, nom)
);

CREATE INDEX categorie_parent ON ledger.categorie (id_parent);

-- RG-CAT-01, RG-CAT-02 : catégories système, chacune d'une couleur fixe de la palette (RG-CAT-04).
INSERT INTO ledger.categorie (id_categorie, id_utilisateur, id_parent, code_systeme, nom, couleur, cree_le)
SELECT pg_catalog.uuidv7(), NULL, NULL, code, nom, couleur, pg_catalog.now()
FROM (VALUES
    ('loyer',              'Loyer',                                   '#3949AB'),
    ('courses',            'Courses',                                 '#43A047'),
    ('restaurants_sorties','Restaurants et sorties',                  '#FB8C00'),
    ('transports',         'Transports',                              '#00ACC1'),
    ('sante',              'Santé',                                   '#E53935'),
    ('shopping',           'Shopping',                                '#8E24AA'),
    ('loisirs',            'Loisirs',                                 '#FDD835'),
    ('abonnements',        'Abonnements',                             '#D81B60'),
    ('factures',           'Factures (énergie, téléphone, internet)', '#6D4C41'),
    ('assurances',         'Assurances',                              '#546E7A'),
    ('impots_taxes',       'Impôts et taxes',                         '#FFB300'),
    ('epargne',            'Épargne',                                 '#00897B'),
    ('voyages',            'Voyages',                                 '#039BE5'),
    ('frais_bancaires',    'Frais bancaires',                         '#F4511E'),
    ('retraits_especes',   'Retraits d''espèces',                     '#1E88E5'),
    ('autres_depenses',    'Autres dépenses',                         '#5E35B1'),
    ('revenus',            'Revenus',                                 '#7CB342'),
    ('virements_internes', 'Virements internes',                      '#757575'),
    ('a_classer',          'À classer',                               '#263238')
) AS systeme (code, nom, couleur);

-- RG-CAT-03, RG-CAT-04, RG-CAT-05, RG-CAT-06 : niveaux, parent visible, nom réservé, limite.
-- Les créations et les modifications d'un même utilisateur passent une à une (verrou consultatif) : sans cela,
-- une sous-catégorie créée sous C pendant que C descend sous D donnerait trois niveaux. Chaque requête qui suit
-- le verrou voit ce que la transaction précédente a validé.
-- Chaque refus porte le nom d'une contrainte : l'application le traduit par ce nom, jamais par le message.
CREATE FUNCTION ledger.verifier_categorie() RETURNS trigger
    LANGUAGE plpgsql
    SET search_path = ''
AS $$
DECLARE
    parent record;
BEGIN
    IF NEW.id_utilisateur IS NULL THEN
        RAISE EXCEPTION 'Les catégories système ne se créent ni ne se modifient.'
            USING ERRCODE = 'check_violation', CONSTRAINT = 'categorie_systeme_protegee';
    END IF;

    PERFORM pg_catalog.pg_advisory_xact_lock(
        pg_catalog.hashtextextended('ledger.categorie:' || NEW.id_utilisateur::text, 0));

    IF TG_OP = 'INSERT' AND (SELECT pg_catalog.count(*) FROM ledger.categorie
                             WHERE id_utilisateur = NEW.id_utilisateur) >= 100 THEN
        RAISE EXCEPTION 'Limite de 100 catégories atteinte.'
            USING ERRCODE = 'check_violation', CONSTRAINT = 'categorie_limite';
    END IF;

    IF NEW.id_parent IS NOT NULL THEN
        SELECT c.id_utilisateur, c.id_parent, c.code_systeme INTO parent
        FROM ledger.categorie AS c WHERE c.id_categorie = NEW.id_parent;
        IF NOT FOUND OR (parent.id_utilisateur IS NOT NULL
                         AND parent.id_utilisateur <> NEW.id_utilisateur) THEN
            RAISE EXCEPTION 'Catégorie parente introuvable.'
                USING ERRCODE = 'check_violation', CONSTRAINT = 'categorie_parent_introuvable';
        END IF;
        IF parent.id_parent IS NOT NULL THEN
            RAISE EXCEPTION 'Deux niveaux de catégories au plus.'
                USING ERRCODE = 'check_violation', CONSTRAINT = 'categorie_deux_niveaux';
        END IF;
        IF parent.code_systeme = 'a_classer' THEN
            RAISE EXCEPTION '« À classer » ne peut pas avoir de sous-catégorie.'
                USING ERRCODE = 'check_violation', CONSTRAINT = 'categorie_a_classer_sans_enfant';
        END IF;
        IF TG_OP = 'UPDATE' AND EXISTS (SELECT FROM ledger.categorie AS c
                                        WHERE c.id_parent = NEW.id_categorie) THEN
            RAISE EXCEPTION 'Une catégorie qui a des sous-catégories reste au premier niveau.'
                USING ERRCODE = 'check_violation', CONSTRAINT = 'categorie_parent_premier_niveau';
        END IF;
    ELSIF EXISTS (SELECT FROM ledger.categorie AS c
                  WHERE c.id_utilisateur IS NULL
                    AND c.nom = NEW.nom COLLATE ledger.insensible) THEN
        RAISE EXCEPTION 'Ce nom est celui d''une catégorie système.'
            USING ERRCODE = 'check_violation', CONSTRAINT = 'categorie_nom_reserve';
    END IF;

    RETURN NEW;
END
$$;

CREATE TRIGGER categorie_verifier
    BEFORE INSERT OR UPDATE ON ledger.categorie
    FOR EACH ROW EXECUTE FUNCTION ledger.verifier_categorie();

-- RG-SYN-04, RG-SYN-05, RG-SYN-06, RG-CLA-01, RG-CLA-04, RG-STA-02
CREATE TABLE ledger.paiement (
    id_paiement             uuid          PRIMARY KEY,
    id_compte               uuid          NOT NULL,
    id_utilisateur          uuid          NOT NULL,
    id_categorie            uuid          NOT NULL REFERENCES ledger.categorie (id_categorie),
    identifiant_fournisseur text          NOT NULL
                                          CHECK (pg_catalog.length(identifiant_fournisseur) BETWEEN 1 AND 64),
    date_operation          date          NOT NULL,
    montant                 numeric(19,4) NOT NULL,
    devise                  char(3)       NOT NULL CHECK (devise ~ '^[A-Z]{3}$'),
    libelle                 text          NOT NULL CHECK (pg_catalog.length(libelle) <= 2000),
    cle_marchand            text          CHECK (pg_catalog.length(cle_marchand) BETWEEN 1 AND 200),
    nom_marchand            text          CHECK (pg_catalog.length(nom_marchand) BETWEEN 1 AND 200),
    montant_origine         numeric(19,4),
    devise_origine          char(3)       CHECK (devise_origine ~ '^[A-Z]{3}$'),
    categorie_fournisseur   text          CHECK (pg_catalog.length(categorie_fournisseur) BETWEEN 1 AND 100),
    code_mcc                char(4)       CHECK (code_mcc ~ '^[0-9]{4}$'),
    statut                  text          NOT NULL CHECK (statut IN ('en_attente', 'comptabilise')),
    source_categorie        text          NOT NULL CHECK (source_categorie IN ('manuelle', 'regle', 'defaut')),
    importe_le              timestamptz   NOT NULL,
    modifie_le              timestamptz   NOT NULL,
    CONSTRAINT paiement_unique_par_compte UNIQUE (id_compte, identifiant_fournisseur),
    CONSTRAINT paiement_origine_complete CHECK ((montant_origine IS NULL) = (devise_origine IS NULL)),
    CONSTRAINT paiement_marchand_complet CHECK ((cle_marchand IS NULL) = (nom_marchand IS NULL)),
    CONSTRAINT paiement_modifie_apres_import CHECK (modifie_le >= importe_le)
);

CREATE INDEX paiement_utilisateur_date ON ledger.paiement (id_utilisateur, date_operation);
CREATE INDEX paiement_utilisateur_marchand ON ledger.paiement (id_utilisateur, cle_marchand);
CREATE INDEX paiement_categorie ON ledger.paiement (id_categorie);

-- RG-CLA-03, RG-CLA-06, RG-CLA-07 ; nom_marchand : nom lisible du marchand, affiché dans la liste des règles.
CREATE TABLE ledger.regle_classement (
    id_regle       uuid        PRIMARY KEY,
    id_utilisateur uuid        NOT NULL,
    id_categorie   uuid        NOT NULL REFERENCES ledger.categorie (id_categorie),
    cle_marchand   text        NOT NULL CHECK (pg_catalog.length(cle_marchand) BETWEEN 1 AND 200),
    nom_marchand   text        NOT NULL CHECK (pg_catalog.length(nom_marchand) BETWEEN 1 AND 200),
    cree_le        timestamptz NOT NULL,
    CONSTRAINT regle_une_par_marchand UNIQUE (id_utilisateur, cle_marchand)
);

CREATE INDEX regle_categorie ON ledger.regle_classement (id_categorie);

-- RG-SYN-06 : catégorie choisie sur un paiement en attente disparu sans remplaçant connu. Le paiement
-- comptabilisé qui le remplace peut arriver plus tard ; il reprend alors ce choix. Gardé 30 jours au plus.
CREATE TABLE ledger.choix_attente (
    id_choix       uuid          PRIMARY KEY,
    id_compte      uuid          NOT NULL,
    id_utilisateur uuid          NOT NULL,
    id_categorie   uuid          NOT NULL REFERENCES ledger.categorie (id_categorie) ON DELETE CASCADE,
    date_operation date          NOT NULL,
    montant        numeric(19,4) NOT NULL,
    devise         char(3)       NOT NULL CHECK (devise ~ '^[A-Z]{3}$'),
    cle_marchand   text          CHECK (pg_catalog.length(cle_marchand) BETWEEN 1 AND 200),
    importe_le     timestamptz   NOT NULL,
    cree_le        timestamptz   NOT NULL
);

CREATE INDEX choix_attente_compte ON ledger.choix_attente (id_compte);
CREATE INDEX choix_attente_utilisateur ON ledger.choix_attente (id_utilisateur);
CREATE INDEX choix_attente_categorie ON ledger.choix_attente (id_categorie);

-- RG-USR-08 : un paiement, une règle ou un choix ne peut viser qu'une catégorie système ou de son
-- utilisateur. Nécessaire car la vérification d'une clé étrangère ignore la Row Level Security.
-- RG-CLA-01 : un paiement classé par défaut l'est toujours dans une catégorie système.
CREATE FUNCTION ledger.verifier_categorie_visee() RETURNS trigger
    LANGUAGE plpgsql
    SET search_path = ''
AS $$
DECLARE
    proprietaire uuid;
BEGIN
    SELECT c.id_utilisateur INTO proprietaire
    FROM ledger.categorie AS c WHERE c.id_categorie = NEW.id_categorie;
    IF NOT FOUND OR (proprietaire IS NOT NULL AND proprietaire <> NEW.id_utilisateur) THEN
        RAISE EXCEPTION 'Catégorie introuvable.'
            USING ERRCODE = 'check_violation', CONSTRAINT = 'categorie_visee_introuvable';
    END IF;
    IF TG_TABLE_NAME = 'paiement' THEN
        IF NEW.source_categorie = 'defaut' AND proprietaire IS NOT NULL THEN
            RAISE EXCEPTION 'Un paiement classé par défaut l''est dans une catégorie système.'
                USING ERRCODE = 'check_violation', CONSTRAINT = 'paiement_defaut_systeme';
        END IF;
    END IF;
    RETURN NEW;
END
$$;

CREATE TRIGGER paiement_verifier_categorie
    BEFORE INSERT OR UPDATE OF id_categorie, id_utilisateur, source_categorie ON ledger.paiement
    FOR EACH ROW EXECUTE FUNCTION ledger.verifier_categorie_visee();

CREATE TRIGGER regle_verifier_categorie
    BEFORE INSERT OR UPDATE OF id_categorie, id_utilisateur ON ledger.regle_classement
    FOR EACH ROW EXECUTE FUNCTION ledger.verifier_categorie_visee();

CREATE TRIGGER choix_attente_verifier_categorie
    BEFORE INSERT OR UPDATE OF id_categorie, id_utilisateur ON ledger.choix_attente
    FOR EACH ROW EXECUTE FUNCTION ledger.verifier_categorie_visee();

-- RG-CLA-07 : 500 règles au plus.
CREATE FUNCTION ledger.limiter_regles() RETURNS trigger
    LANGUAGE plpgsql
    SET search_path = ''
AS $$
BEGIN
    PERFORM pg_catalog.pg_advisory_xact_lock(
        pg_catalog.hashtextextended('ledger.regle_classement:' || NEW.id_utilisateur::text, 0));
    IF (SELECT pg_catalog.count(*) FROM ledger.regle_classement
        WHERE id_utilisateur = NEW.id_utilisateur) >= 500 THEN
        RAISE EXCEPTION 'Limite de 500 règles de classement atteinte.'
            USING ERRCODE = 'check_violation', CONSTRAINT = 'regle_limite';
    END IF;
    RETURN NEW;
END
$$;

CREATE TRIGGER regle_limiter
    BEFORE INSERT ON ledger.regle_classement
    FOR EACH ROW EXECUTE FUNCTION ledger.limiter_regles();

-- RG-CNX-03 : 5 connexions au plus. L'application prend le même verrou avant de compter, pour révoquer
-- chez le fournisseur une connexion en trop au lieu de la laisser vivre là-bas.
CREATE FUNCTION banking.limiter_connexions() RETURNS trigger
    LANGUAGE plpgsql
    SET search_path = ''
AS $$
BEGIN
    PERFORM pg_catalog.pg_advisory_xact_lock(
        pg_catalog.hashtextextended('banking.connexion:' || NEW.id_utilisateur::text, 0));
    IF (SELECT pg_catalog.count(*) FROM banking.connexion
        WHERE id_utilisateur = NEW.id_utilisateur) >= 5 THEN
        RAISE EXCEPTION 'Limite de 5 connexions bancaires atteinte.'
            USING ERRCODE = 'check_violation', CONSTRAINT = 'connexion_limite';
    END IF;
    RETURN NEW;
END
$$;

CREATE TRIGGER connexion_limiter
    BEFORE INSERT ON banking.connexion
    FOR EACH ROW EXECUTE FUNCTION banking.limiter_connexions();

-- ===================================================================================================
-- Module Subscriptions
-- ===================================================================================================

-- RG-ABO-02 à RG-ABO-07, RG-ALE-04
CREATE TABLE subscriptions.abonnement (
    id_abonnement        uuid          PRIMARY KEY,
    id_utilisateur       uuid          NOT NULL,
    cle_marchand         text          NOT NULL CHECK (pg_catalog.length(cle_marchand) BETWEEN 1 AND 200),
    nom                  text          NOT NULL CHECK (pg_catalog.length(nom) BETWEEN 1 AND 100
                                                       AND nom = pg_catalog.btrim(nom)),
    periodicite          text          NOT NULL
                                       CHECK (periodicite IN ('hebdomadaire', 'mensuelle', 'trimestrielle', 'annuelle')),
    devise               char(3)       NOT NULL CHECK (devise ~ '^[A-Z]{3}$'),
    montant_actuel       numeric(19,4) NOT NULL CHECK (montant_actuel > 0),
    dernier_paiement_le  date          NOT NULL,
    prochain_paiement_le date          NOT NULL,
    decision             text          NOT NULL CHECK (decision IN ('a_confirmer', 'confirme', 'ignore')),
    activite             text          NOT NULL CHECK (activite IN ('actif', 'termine')),
    alertes_prix         boolean       NOT NULL DEFAULT true,
    detecte_le           timestamptz   NOT NULL,
    CONSTRAINT abonnement_prochain_apres_dernier CHECK (prochain_paiement_le > dernier_paiement_le),
    CONSTRAINT abonnement_proprietaire UNIQUE (id_abonnement, id_utilisateur)
);

CREATE INDEX abonnement_utilisateur_marchand ON subscriptions.abonnement (id_utilisateur, cle_marchand, devise);

-- RG-ABO-04 (historique des montants), RG-ABO-06, RG-ALE-01, RG-ALE-02
-- Le montant est exprimé dans la devise de l'abonnement (devise d'origine quand elle existe, RG-ABO-02).
CREATE TABLE subscriptions.prelevement (
    id_paiement    uuid          PRIMARY KEY,
    id_abonnement  uuid          NOT NULL,
    id_utilisateur uuid          NOT NULL,
    date_operation date          NOT NULL,
    montant        numeric(19,4) NOT NULL CHECK (montant > 0),
    CONSTRAINT prelevement_abonnement FOREIGN KEY (id_abonnement, id_utilisateur)
        REFERENCES subscriptions.abonnement (id_abonnement, id_utilisateur) ON DELETE CASCADE
);

CREATE INDEX prelevement_abonnement_date ON subscriptions.prelevement (id_abonnement, date_operation);
CREATE INDEX prelevement_utilisateur ON subscriptions.prelevement (id_utilisateur);

-- ===================================================================================================
-- Module Notifications
-- ===================================================================================================

-- RG-ALE-01, RG-ALE-02, RG-ALE-05, RG-ALE-06, RG-ALE-07
CREATE TABLE notifications.alerte (
    id_alerte         uuid          PRIMARY KEY,
    id_utilisateur    uuid          NOT NULL,
    id_abonnement     uuid,
    id_connexion      uuid,
    type              text          NOT NULL CHECK (type IN ('doublon', 'hausse_prix',
                                                    'consentement_bientot_expire', 'consentement_expire',
                                                    'connexion_en_erreur')),
    cle_evenement     text          NOT NULL CHECK (pg_catalog.length(cle_evenement) BETWEEN 1 AND 200),
    nom_sujet         text          NOT NULL CHECK (pg_catalog.length(nom_sujet) BETWEEN 1 AND 200),
    montant_precedent numeric(19,4),
    montant           numeric(19,4),
    devise            char(3)       CHECK (devise ~ '^[A-Z]{3}$'),
    date_precedente   date,
    date_evenement    date,
    cree_le           timestamptz   NOT NULL,
    lue_le            timestamptz,
    CONSTRAINT alerte_evenement_unique UNIQUE (id_utilisateur, cle_evenement),
    CONSTRAINT alerte_lue_apres_creation CHECK (lue_le >= cree_le),
    CONSTRAINT alerte_details_selon_type CHECK (
        CASE type
            WHEN 'doublon' THEN
                id_abonnement IS NOT NULL AND id_connexion IS NULL
                AND montant_precedent IS NOT NULL AND montant IS NOT NULL AND devise IS NOT NULL
                AND date_precedente IS NOT NULL AND date_evenement IS NOT NULL
                AND date_evenement >= date_precedente
            WHEN 'hausse_prix' THEN
                id_abonnement IS NOT NULL AND id_connexion IS NULL
                AND montant_precedent IS NOT NULL AND montant IS NOT NULL AND devise IS NOT NULL
                AND montant > montant_precedent AND date_evenement IS NOT NULL
            WHEN 'connexion_en_erreur' THEN
                id_connexion IS NOT NULL AND id_abonnement IS NULL
                AND montant_precedent IS NULL AND montant IS NULL AND devise IS NULL
                AND date_precedente IS NULL
            ELSE
                id_connexion IS NOT NULL AND id_abonnement IS NULL
                AND montant_precedent IS NULL AND montant IS NULL AND devise IS NULL
                AND date_precedente IS NULL AND date_evenement IS NOT NULL
        END
    )
);

CREATE INDEX alerte_utilisateur_date ON notifications.alerte (id_utilisateur, cree_le DESC);
CREATE INDEX alerte_abonnement ON notifications.alerte (id_abonnement) WHERE id_abonnement IS NOT NULL;
CREATE INDEX alerte_connexion ON notifications.alerte (id_connexion) WHERE id_connexion IS NOT NULL;
CREATE INDEX alerte_date ON notifications.alerte (cree_le);

-- ===================================================================================================
-- Row Level Security (RG-USR-08, ADR 0002)
-- Activée et forcée sur chaque table qui porte des données d'un utilisateur. walletflow_api ne voit que
-- l'utilisateur courant. walletflow_systeme n'a de politiques que sur les tables de ses traitements, et ses
-- droits par colonne bornent ce qu'il lit et modifie. walletflow_proprietaire n'a aucune politique : il ne
-- voit rien.
-- ===================================================================================================

ALTER TABLE users.utilisateur ENABLE ROW LEVEL SECURITY;
ALTER TABLE users.utilisateur FORCE ROW LEVEL SECURITY;
-- Lecture : par le sub du jeton (requête HTTP) ou par l'identifiant interne (traitement d'arrière-plan
-- au nom de l'utilisateur, par exemple l'envoi d'une alerte par e-mail). Création et modification :
-- seulement avec le sub du jeton.
CREATE POLICY utilisateur_lecture ON users.utilisateur FOR SELECT TO walletflow_api
    USING (sub_keycloak = commun.sub_courant() OR id_utilisateur = commun.utilisateur_courant());
CREATE POLICY utilisateur_ajout ON users.utilisateur FOR INSERT TO walletflow_api
    WITH CHECK (sub_keycloak = commun.sub_courant());
CREATE POLICY utilisateur_modification ON users.utilisateur FOR UPDATE TO walletflow_api
    USING (sub_keycloak = commun.sub_courant())
    WITH CHECK (sub_keycloak = commun.sub_courant());
-- Comptes inactifs et suppressions (RG-RGPD-02, RG-RGPD-04) : tous les profils, colonnes bornées par les droits.
CREATE POLICY utilisateur_systeme_lecture ON users.utilisateur FOR SELECT TO walletflow_systeme
    USING (true);
CREATE POLICY utilisateur_systeme_modification ON users.utilisateur FOR UPDATE TO walletflow_systeme
    USING (true) WITH CHECK (true);
CREATE POLICY utilisateur_systeme_suppression ON users.utilisateur FOR DELETE TO walletflow_systeme
    USING (true);

ALTER TABLE banking.client_bancaire ENABLE ROW LEVEL SECURITY;
ALTER TABLE banking.client_bancaire FORCE ROW LEVEL SECURITY;
CREATE POLICY client_bancaire_proprietaire ON banking.client_bancaire TO walletflow_api
    USING (id_utilisateur = commun.utilisateur_courant())
    WITH CHECK (id_utilisateur = commun.utilisateur_courant());
-- Rattacher un callback Salt Edge à son utilisateur (ADR 0004).
CREATE POLICY client_bancaire_systeme ON banking.client_bancaire FOR SELECT TO walletflow_systeme
    USING (true);

ALTER TABLE banking.connexion ENABLE ROW LEVEL SECURITY;
ALTER TABLE banking.connexion FORCE ROW LEVEL SECURITY;
CREATE POLICY connexion_proprietaire ON banking.connexion TO walletflow_api
    USING (id_utilisateur = commun.utilisateur_courant())
    WITH CHECK (id_utilisateur = commun.utilisateur_courant());
-- Répartir la vérification quotidienne (RG-SYN-02).
CREATE POLICY connexion_systeme ON banking.connexion FOR SELECT TO walletflow_systeme
    USING (true);

ALTER TABLE banking.compte ENABLE ROW LEVEL SECURITY;
ALTER TABLE banking.compte FORCE ROW LEVEL SECURITY;
CREATE POLICY compte_proprietaire ON banking.compte TO walletflow_api
    USING (id_utilisateur = commun.utilisateur_courant())
    WITH CHECK (id_utilisateur = commun.utilisateur_courant());

ALTER TABLE ledger.categorie ENABLE ROW LEVEL SECURITY;
ALTER TABLE ledger.categorie FORCE ROW LEVEL SECURITY;
CREATE POLICY categorie_lecture ON ledger.categorie FOR SELECT TO walletflow_api
    USING (id_utilisateur IS NULL OR id_utilisateur = commun.utilisateur_courant());
CREATE POLICY categorie_ajout ON ledger.categorie FOR INSERT TO walletflow_api
    WITH CHECK (id_utilisateur = commun.utilisateur_courant());
CREATE POLICY categorie_modification ON ledger.categorie FOR UPDATE TO walletflow_api
    USING (id_utilisateur = commun.utilisateur_courant())
    WITH CHECK (id_utilisateur = commun.utilisateur_courant());
CREATE POLICY categorie_suppression ON ledger.categorie FOR DELETE TO walletflow_api
    USING (id_utilisateur = commun.utilisateur_courant());

ALTER TABLE ledger.paiement ENABLE ROW LEVEL SECURITY;
ALTER TABLE ledger.paiement FORCE ROW LEVEL SECURITY;
CREATE POLICY paiement_proprietaire ON ledger.paiement TO walletflow_api
    USING (id_utilisateur = commun.utilisateur_courant())
    WITH CHECK (id_utilisateur = commun.utilisateur_courant());

ALTER TABLE ledger.regle_classement ENABLE ROW LEVEL SECURITY;
ALTER TABLE ledger.regle_classement FORCE ROW LEVEL SECURITY;
CREATE POLICY regle_proprietaire ON ledger.regle_classement TO walletflow_api
    USING (id_utilisateur = commun.utilisateur_courant())
    WITH CHECK (id_utilisateur = commun.utilisateur_courant());

ALTER TABLE ledger.choix_attente ENABLE ROW LEVEL SECURITY;
ALTER TABLE ledger.choix_attente FORCE ROW LEVEL SECURITY;
CREATE POLICY choix_attente_proprietaire ON ledger.choix_attente TO walletflow_api
    USING (id_utilisateur = commun.utilisateur_courant())
    WITH CHECK (id_utilisateur = commun.utilisateur_courant());

ALTER TABLE subscriptions.abonnement ENABLE ROW LEVEL SECURITY;
ALTER TABLE subscriptions.abonnement FORCE ROW LEVEL SECURITY;
CREATE POLICY abonnement_proprietaire ON subscriptions.abonnement TO walletflow_api
    USING (id_utilisateur = commun.utilisateur_courant())
    WITH CHECK (id_utilisateur = commun.utilisateur_courant());
-- Répartir le recalcul quotidien de l'activité entre les utilisateurs qui ont un abonnement actif (RG-ABO-07).
CREATE POLICY abonnement_systeme ON subscriptions.abonnement FOR SELECT TO walletflow_systeme
    USING (true);

ALTER TABLE subscriptions.prelevement ENABLE ROW LEVEL SECURITY;
ALTER TABLE subscriptions.prelevement FORCE ROW LEVEL SECURITY;
CREATE POLICY prelevement_proprietaire ON subscriptions.prelevement TO walletflow_api
    USING (id_utilisateur = commun.utilisateur_courant())
    WITH CHECK (id_utilisateur = commun.utilisateur_courant());

ALTER TABLE notifications.alerte ENABLE ROW LEVEL SECURITY;
ALTER TABLE notifications.alerte FORCE ROW LEVEL SECURITY;
CREATE POLICY alerte_proprietaire ON notifications.alerte TO walletflow_api
    USING (id_utilisateur = commun.utilisateur_courant())
    WITH CHECK (id_utilisateur = commun.utilisateur_courant());
-- Purge des alertes de plus de 12 mois (RG-ALE-07).
CREATE POLICY alerte_systeme_lecture ON notifications.alerte FOR SELECT TO walletflow_systeme
    USING (true);
CREATE POLICY alerte_systeme_suppression ON notifications.alerte FOR DELETE TO walletflow_systeme
    USING (true);

-- ===================================================================================================
-- Droits. Rien n'est accordé à PUBLIC. Les colonnes qui ne doivent jamais changer (identifiants,
-- propriétaire, dates de création) ne sont pas modifiables.
-- ===================================================================================================

REVOKE ALL ON SCHEMA commun, users, banking, ledger, subscriptions, notifications FROM PUBLIC;
REVOKE ALL ON FUNCTION commun.utilisateur_courant(), commun.sub_courant() FROM PUBLIC;

GRANT USAGE ON SCHEMA commun, users, banking, ledger, subscriptions, notifications
    TO walletflow_api, walletflow_systeme;
GRANT EXECUTE ON FUNCTION commun.utilisateur_courant(), commun.sub_courant()
    TO walletflow_api, walletflow_systeme;

-- walletflow_api : l'application, au nom de l'utilisateur courant.
GRANT SELECT, INSERT ON users.utilisateur TO walletflow_api;
GRANT UPDATE (email, version_cgu, cgu_acceptees_le, alertes_email, derniere_connexion_le,
              inactivite_signalee_le, suppression_demandee_le) ON users.utilisateur TO walletflow_api;

GRANT SELECT, INSERT, DELETE ON banking.client_bancaire TO walletflow_api;
GRANT SELECT, INSERT, DELETE ON banking.connexion TO walletflow_api;
GRANT UPDATE (etat, fin_consentement, premier_import_fini_le, derniere_synchro_le, echecs_depuis,
              actualisation_possible_le, tentative_doublon_le) ON banking.connexion TO walletflow_api;
GRANT SELECT, INSERT ON banking.compte TO walletflow_api;
GRANT UPDATE (nom, type, clos) ON banking.compte TO walletflow_api;

GRANT SELECT, INSERT, DELETE ON ledger.categorie TO walletflow_api;
GRANT UPDATE (nom, couleur, id_parent) ON ledger.categorie TO walletflow_api;
GRANT SELECT, INSERT, DELETE ON ledger.paiement TO walletflow_api;
GRANT UPDATE (id_categorie, source_categorie, date_operation, montant, libelle, cle_marchand, nom_marchand,
              montant_origine, devise_origine, categorie_fournisseur, code_mcc, statut, modifie_le)
    ON ledger.paiement TO walletflow_api;
GRANT SELECT, INSERT, DELETE ON ledger.regle_classement TO walletflow_api;
GRANT UPDATE (id_categorie, nom_marchand) ON ledger.regle_classement TO walletflow_api;
GRANT SELECT, INSERT, DELETE ON ledger.choix_attente TO walletflow_api;
GRANT UPDATE (id_categorie) ON ledger.choix_attente TO walletflow_api;

GRANT SELECT, INSERT, DELETE ON subscriptions.abonnement TO walletflow_api;
GRANT UPDATE (nom, periodicite, montant_actuel, dernier_paiement_le, prochain_paiement_le, decision,
              activite, alertes_prix) ON subscriptions.abonnement TO walletflow_api;
GRANT SELECT, INSERT, DELETE ON subscriptions.prelevement TO walletflow_api;

GRANT SELECT, INSERT, DELETE ON notifications.alerte TO walletflow_api;
GRANT UPDATE (lue_le) ON notifications.alerte TO walletflow_api;

-- walletflow_systeme : planification et purges, pour tous les utilisateurs, colonne par colonne. Il ne lit
-- ni adresse e-mail, ni identifiant Keycloak, ni montant, ni libellé.
-- Comptes inactifs et suppressions (RG-RGPD-02, RG-RGPD-04) : la marque de suppression est posée par ce rôle,
-- car un traitement d'arrière-plan n'a pas le sub Keycloak qu'exige la politique de walletflow_api.
GRANT SELECT (id_utilisateur, derniere_connexion_le, inactivite_signalee_le, suppression_demandee_le)
    ON users.utilisateur TO walletflow_systeme;
GRANT UPDATE (inactivite_signalee_le, suppression_demandee_le) ON users.utilisateur TO walletflow_systeme;
GRANT DELETE ON users.utilisateur TO walletflow_systeme;
-- Rattacher un callback Salt Edge à son utilisateur (ADR 0004) : jamais l'identifiant externe.
GRANT SELECT (id_utilisateur, identifiant_fournisseur) ON banking.client_bancaire TO walletflow_systeme;
GRANT SELECT (id_utilisateur, id_connexion) ON banking.connexion TO walletflow_systeme;
GRANT SELECT (id_utilisateur, activite) ON subscriptions.abonnement TO walletflow_systeme;
GRANT SELECT (id_alerte, cree_le) ON notifications.alerte TO walletflow_systeme;
GRANT DELETE ON notifications.alerte TO walletflow_systeme;

RESET ROLE;
