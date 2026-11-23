-- Copie exacte du script de la section 2 du MPD (Docs/merise/mpd.md).
-- Toute modification du schéma se fait d'abord dans le MPD, puis ici.

-- WalletFlow : création de la base (PostgreSQL 13 ou plus)
-- À exécuter sur une base vide, avec un compte administrateur de PostgreSQL.

BEGIN;

-- 1. Utilisateur et sécurité du compte (GR Auth, GR Perso, SS §2, §3, §11)

CREATE TABLE utilisateur (
    id_utilisateur           UUID         PRIMARY KEY DEFAULT gen_random_uuid(),
    email_utilisateur        VARCHAR(254) NOT NULL UNIQUE,
    mot_de_passe_hash        VARCHAR(255) NOT NULL,
    nom_utilisateur          VARCHAR(50),
    prenom_utilisateur       VARCHAR(50),
    role_utilisateur         VARCHAR(20)  NOT NULL DEFAULT 'utilisateur',
    email_confirme           BOOLEAN      NOT NULL DEFAULT FALSE,
    double_auth_activee      BOOLEAN      NOT NULL DEFAULT FALSE,
    secret_totp_chiffre      VARCHAR(255),
    canal_notification       VARCHAR(10)  NOT NULL DEFAULT 'email',
    nb_tentatives_echouees   SMALLINT     NOT NULL DEFAULT 0,
    nb_blocages              SMALLINT     NOT NULL DEFAULT 0,
    date_fin_blocage         TIMESTAMPTZ,
    date_demande_suppression TIMESTAMPTZ,
    dernier_mois_suggestions DATE,
    dernier_pas_totp         BIGINT,
    version_cgu_acceptee     VARCHAR(20),
    date_acceptation_cgu     TIMESTAMPTZ,
    CONSTRAINT ck_utilisateur_email CHECK (email_utilisateur = lower(email_utilisateur)),
    CONSTRAINT ck_utilisateur_nom CHECK (char_length(nom_utilisateur) >= 1),
    CONSTRAINT ck_utilisateur_prenom CHECK (char_length(prenom_utilisateur) >= 1),
    CONSTRAINT ck_utilisateur_role CHECK (role_utilisateur IN ('utilisateur', 'administrateur')),
    CONSTRAINT ck_utilisateur_totp CHECK (double_auth_activee = (secret_totp_chiffre IS NOT NULL)),
    CONSTRAINT ck_utilisateur_canal CHECK (
        canal_notification IN ('email', 'telephone', 'les_deux')),
    CONSTRAINT ck_utilisateur_mois_suggestions CHECK (EXTRACT(DAY FROM dernier_mois_suggestions) = 1),
    CONSTRAINT ck_utilisateur_tentatives CHECK (nb_tentatives_echouees BETWEEN 0 AND 5),
    CONSTRAINT ck_utilisateur_blocages CHECK (nb_blocages BETWEEN 0 AND 8),
    CONSTRAINT ck_utilisateur_pas_totp CHECK (dernier_pas_totp IS NULL OR (double_auth_activee AND dernier_pas_totp > 0)),
    CONSTRAINT ck_utilisateur_mot_de_passe CHECK (char_length(mot_de_passe_hash) >= 1),
    CONSTRAINT ck_utilisateur_version_cgu CHECK (char_length(version_cgu_acceptee) >= 1),
    CONSTRAINT ck_utilisateur_cgu CHECK ((version_cgu_acceptee IS NULL) = (date_acceptation_cgu IS NULL))
);

CREATE TABLE code_secours (
    id_code_secours               UUID         PRIMARY KEY DEFAULT gen_random_uuid(),
    empreinte_code_secours        VARCHAR(255) NOT NULL,
    date_utilisation_code_secours TIMESTAMPTZ,
    id_utilisateur                UUID         NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE
);

CREATE TABLE jeton (
    id_jeton               UUID         PRIMARY KEY DEFAULT gen_random_uuid(),
    type_jeton             VARCHAR(30)  NOT NULL,
    empreinte_jeton        CHAR(64)     NOT NULL UNIQUE,
    date_expiration_jeton  TIMESTAMPTZ  NOT NULL,
    date_utilisation_jeton TIMESTAMPTZ,
    nouvel_email           VARCHAR(254),
    nb_essais_jeton        SMALLINT     NOT NULL DEFAULT 0,
    id_utilisateur         UUID         NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    CONSTRAINT ck_jeton_type CHECK (type_jeton IN (
        'confirmation_inscription', 'recuperation_mdp', 'deblocage', 'changement_email',
        'desactivation_double_auth')),
    CONSTRAINT ck_jeton_nouvel_email CHECK (
        (type_jeton = 'changement_email') = (nouvel_email IS NOT NULL)),
    CONSTRAINT ck_jeton_nouvel_email_minuscules CHECK (nouvel_email = lower(nouvel_email)),
    CONSTRAINT ck_jeton_essais CHECK (nb_essais_jeton BETWEEN 0 AND 5),
    CONSTRAINT ck_jeton_essais_type CHECK (
        nb_essais_jeton = 0 OR type_jeton IN ('confirmation_inscription', 'changement_email', 'desactivation_double_auth'))
);

-- Un appareil inutilisé depuis un an est oublié, sauf le plus récent du compte ; un compte en garde 20 au plus (SS §3).
CREATE TABLE appareil (
    id_appareil                      UUID         PRIMARY KEY DEFAULT gen_random_uuid(),
    jeton_appareil                   CHAR(64)     NOT NULL UNIQUE,
    jeton_push                       VARCHAR(255),
    id_utilisateur                   UUID         NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    date_derniere_connexion_appareil TIMESTAMPTZ  NOT NULL DEFAULT now()
);

-- Une session expire après 30 minutes sans activité, et 12 heures après sa création ; un compte en garde 10 au plus (SS §3).
CREATE TABLE session (
    id_session             CHAR(64)     PRIMARY KEY,
    date_derniere_activite TIMESTAMPTZ  NOT NULL DEFAULT now(),
    id_utilisateur         UUID         NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    date_creation_session  TIMESTAMPTZ  NOT NULL DEFAULT now(),
    CONSTRAINT ck_session_dates CHECK (date_creation_session <= date_derniere_activite)
);

CREATE TABLE evenement_securite (
    id_evenement         UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
    type_evenement       VARCHAR(30) NOT NULL,
    resultat_evenement   VARCHAR(10) NOT NULL,
    date_evenement       TIMESTAMPTZ NOT NULL DEFAULT now(),
    adresse_ip_evenement INET,
    id_utilisateur       UUID
        REFERENCES utilisateur (id_utilisateur) ON DELETE SET NULL,
    id_utilisateur_vise  UUID
        REFERENCES utilisateur (id_utilisateur) ON DELETE SET NULL,
    CONSTRAINT ck_evenement_type CHECK (type_evenement IN (
        'connexion', 'blocage', 'deblocage', 'recuperation_mdp', 'changement_mdp',
        'changement_email', 'activation_double_auth', 'desactivation_double_auth',
        'connexion_banque', 'deconnexion_banque', 'export_donnees', 'demande_suppression',
        'action_admin', 'changement_role', 'acces_refuse')),
    CONSTRAINT ck_evenement_resultat CHECK (resultat_evenement IN ('succes', 'echec')),
    CONSTRAINT ck_evenement_vise CHECK (type_evenement = 'action_admin' OR id_utilisateur_vise IS NULL)
);

-- Une connexion dont le mot de passe est bon attend son code 5 minutes au plus, avec 5 codes au plus (SS §2). Elle garde
-- l'empreinte SHA-256 de l'empreinte du mot de passe vérifié : un changement de mot de passe pendant l'attente l'annule.
CREATE TABLE connexion_attente (
    empreinte_jeton_attente CHAR(64)    PRIMARY KEY,
    empreinte_mdp_verifie   CHAR(64)    NOT NULL,
    nb_codes_essayes        SMALLINT    NOT NULL DEFAULT 0,
    date_expiration_attente TIMESTAMPTZ NOT NULL,
    id_utilisateur          UUID        NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    CONSTRAINT ck_connexion_attente_codes CHECK (nb_codes_essayes BETWEEN 0 AND 5)
);

-- Le secret d'une activation de la double authentification attend son premier code 10 minutes au plus, chiffré comme
-- celui d'un compte activé (SS §2 et §7).
CREATE TABLE secret_attente (
    id_utilisateur         UUID         PRIMARY KEY
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    secret_chiffre_attente VARCHAR(255) NOT NULL,
    date_expiration_secret TIMESTAMPTZ  NOT NULL
);

-- Les essais comptés par les limites de débit (SS §6), dans une fenêtre glissante. La clé est une empreinte : la table ne
-- garde ni adresse IP ni adresse e-mail. Les essais de plus d'un jour sont effacés chaque jour.
CREATE TABLE essai_limite (
    id_essai   BIGINT      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    cle_limite CHAR(64)    NOT NULL,
    date_essai TIMESTAMPTZ NOT NULL
);

-- Les écritures d'un même utilisateur dans un même domaine passent une par une : chacune réécrit la ligne de son domaine,
-- et la seconde de deux écritures simultanées recommence sur les données à jour (sacs et suggestions, demandes de support).
CREATE TABLE verrou_utilisateur (
    id_utilisateur UUID        NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    domaine_verrou VARCHAR(10) NOT NULL,
    version_verrou BIGINT      NOT NULL DEFAULT 0,
    PRIMARY KEY (id_utilisateur, domaine_verrou),
    CONSTRAINT ck_verrou_domaine CHECK (domaine_verrou IN ('sacs', 'support'))
);

-- 2. Banques, comptes, transactions et catégories (GR Comptes, GR Dépenses)

CREATE TABLE connexion_bancaire (
    id_connexion                 UUID         PRIMARY KEY DEFAULT gen_random_uuid(),
    id_connexion_externe         VARCHAR(100) NOT NULL UNIQUE,
    nom_banque                   VARCHAR(100) NOT NULL,
    statut_connexion             VARCHAR(10)  NOT NULL DEFAULT 'active',
    date_expiration_autorisation TIMESTAMPTZ  NOT NULL,
    id_utilisateur               UUID         NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    date_mise_a_jour_fond        TIMESTAMPTZ,
    CONSTRAINT ux_connexion_utilisateur UNIQUE (id_connexion, id_utilisateur),
    CONSTRAINT ck_connexion_banque CHECK (char_length(nom_banque) >= 1),
    CONSTRAINT ck_connexion_statut CHECK (statut_connexion IN ('active', 'en_erreur', 'expiree'))
);

-- Une autorisation commencée attend le retour de la banque 15 minutes au plus ; un utilisateur en a 5 au plus (SS §7).
-- Une connexion à renouveler appartient toujours à l'utilisateur de l'autorisation.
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

CREATE TABLE compte_bancaire (
    id_compte         UUID         PRIMARY KEY DEFAULT gen_random_uuid(),
    id_compte_externe VARCHAR(100) NOT NULL,
    nom_compte        VARCHAR(50)  NOT NULL,
    solde_compte      INTEGER      NOT NULL,
    date_solde        TIMESTAMPTZ  NOT NULL,
    id_connexion      UUID         NOT NULL
        REFERENCES connexion_bancaire (id_connexion) ON DELETE CASCADE,
    CONSTRAINT ux_compte_externe UNIQUE (id_connexion, id_compte_externe),
    CONSTRAINT ck_compte_nom CHECK (char_length(nom_compte) >= 1),
    CONSTRAINT ck_compte_solde CHECK (solde_compte BETWEEN -1000000000 AND 1000000000)
);

CREATE TABLE categorie (
    id_categorie         UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
    nom_categorie        VARCHAR(50) NOT NULL,
    budget_mensuel       INTEGER,
    est_categorie_autres BOOLEAN     NOT NULL DEFAULT FALSE,
    id_utilisateur       UUID        NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    CONSTRAINT ux_categorie_utilisateur UNIQUE (id_categorie, id_utilisateur),
    CONSTRAINT ck_categorie_nom CHECK (char_length(nom_categorie) >= 1),
    CONSTRAINT ck_categorie_budget CHECK (budget_mensuel BETWEEN 1 AND 1000000000)
);

-- Un utilisateur n'a qu'une seule catégorie « Autres ».
CREATE UNIQUE INDEX ux_categorie_autres ON categorie (id_utilisateur) WHERE est_categorie_autres;

-- Deux catégories d'un même utilisateur ne portent pas le même nom, sans tenir compte des majuscules.
CREATE UNIQUE INDEX ux_categorie_nom ON categorie (id_utilisateur, lower(nom_categorie));

CREATE TABLE transaction (
    id_transaction         UUID         PRIMARY KEY DEFAULT gen_random_uuid(),
    id_transaction_externe VARCHAR(100) NOT NULL,
    date_transaction       DATE         NOT NULL,
    libelle_transaction    VARCHAR(255) NOT NULL,
    montant_transaction    INTEGER      NOT NULL,
    est_transfert_interne  BOOLEAN      NOT NULL DEFAULT FALSE,
    id_compte              UUID         NOT NULL
        REFERENCES compte_bancaire (id_compte) ON DELETE CASCADE,
    id_categorie           UUID         NOT NULL
        REFERENCES categorie (id_categorie) DEFERRABLE INITIALLY DEFERRED,
    CONSTRAINT ux_transaction_externe UNIQUE (id_compte, id_transaction_externe),
    CONSTRAINT ck_transaction_date CHECK (date_transaction >= DATE '2000-01-01'),
    CONSTRAINT ck_transaction_libelle CHECK (char_length(libelle_transaction) >= 1),
    CONSTRAINT ck_transaction_montant CHECK (
        montant_transaction <> 0 AND montant_transaction BETWEEN -1000000000 AND 1000000000)
);

-- Une règle appartient à l'utilisateur de sa catégorie (clé étrangère sur les deux colonnes) : un utilisateur a une seule
-- règle par libellé.
CREATE TABLE regle_classement (
    id_regle_classement UUID         PRIMARY KEY DEFAULT gen_random_uuid(),
    libelle_regle       VARCHAR(255) NOT NULL,
    id_categorie        UUID         NOT NULL,
    id_utilisateur      UUID         NOT NULL,
    CONSTRAINT fk_regle_categorie FOREIGN KEY (id_categorie, id_utilisateur)
        REFERENCES categorie (id_categorie, id_utilisateur) ON DELETE CASCADE,
    CONSTRAINT ck_regle_libelle CHECK (char_length(libelle_regle) >= 1)
);

CREATE UNIQUE INDEX ux_regle_libelle ON regle_classement (id_utilisateur, libelle_regle);

-- 3. Sacs et suggestions (GR Sacs)

CREATE TABLE sac (
    id_sac           UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
    nom_sac          VARCHAR(50) NOT NULL,
    montant_objectif INTEGER,
    date_objectif    DATE,
    id_utilisateur   UUID        NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    CONSTRAINT ck_sac_nom CHECK (char_length(nom_sac) >= 1),
    CONSTRAINT ck_sac_objectif CHECK (montant_objectif BETWEEN 1 AND 1000000000),
    CONSTRAINT ck_sac_date_objectif CHECK (date_objectif IS NULL OR montant_objectif IS NOT NULL)
);

CREATE TABLE suggestion (
    id_suggestion          UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
    regle_suggestion       VARCHAR(30) NOT NULL,
    mois_suggestion        DATE        NOT NULL,
    economie_mensuelle     INTEGER     NOT NULL,
    statut_suggestion      VARCHAR(10) NOT NULL DEFAULT 'proposee',
    date_statut_suggestion TIMESTAMPTZ,
    id_utilisateur         UUID        NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    id_categorie           UUID
        REFERENCES categorie (id_categorie) ON DELETE SET NULL,
    CONSTRAINT ck_suggestion_regle CHECK (regle_suggestion IN (
        'depassement_categorie', 'argent_disponible', 'epargne_insuffisante')),
    CONSTRAINT ck_suggestion_mois CHECK (EXTRACT(DAY FROM mois_suggestion) = 1),
    CONSTRAINT ck_suggestion_economie CHECK (economie_mensuelle BETWEEN 1 AND 1000000000),
    CONSTRAINT ck_suggestion_statut CHECK (
        statut_suggestion IN ('proposee', 'acceptee', 'ignoree')),
    CONSTRAINT ck_suggestion_categorie CHECK (
        id_categorie IS NULL OR regle_suggestion = 'depassement_categorie'),
    CONSTRAINT ck_suggestion_date_statut CHECK (
        (statut_suggestion = 'proposee') = (date_statut_suggestion IS NULL))
);

-- Une seule suggestion par mois pour une même catégorie dépassée, et une seule pour chacune des deux autres règles.
-- Une suggestion acceptée dont la catégorie est supprimée n'a plus de catégorie : elle sort de la première unicité,
-- et la suppression de la catégorie ne peut pas échouer sur deux suggestions du même mois.
CREATE UNIQUE INDEX ux_suggestion_categorie_mois ON suggestion (id_utilisateur, id_categorie, mois_suggestion)
    WHERE regle_suggestion = 'depassement_categorie';
CREATE UNIQUE INDEX ux_suggestion_regle_mois ON suggestion (id_utilisateur, regle_suggestion, mois_suggestion)
    WHERE regle_suggestion <> 'depassement_categorie';

CREATE TABLE mouvement_sac (
    id_mouvement      UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
    montant_mouvement INTEGER     NOT NULL,
    date_mouvement    TIMESTAMPTZ NOT NULL DEFAULT now(),
    id_sac_depart     UUID        REFERENCES sac (id_sac) ON DELETE SET NULL,
    id_sac_arrivee    UUID        REFERENCES sac (id_sac) ON DELETE SET NULL,
    id_suggestion     UUID        UNIQUE
        REFERENCES suggestion (id_suggestion) ON DELETE SET NULL,
    CONSTRAINT ck_mouvement_montant CHECK (montant_mouvement BETWEEN 1 AND 1000000000),
    CONSTRAINT ck_mouvement_un_sac CHECK (id_sac_depart IS NOT NULL OR id_sac_arrivee IS NOT NULL),
    CONSTRAINT ck_mouvement_sacs_differents CHECK (id_sac_depart <> id_sac_arrivee)
);

-- 4. Notifications et support (GR Notif, GR Admin)

CREATE TABLE type_alerte (
    code_type_alerte    VARCHAR(30)  PRIMARY KEY,
    libelle_type_alerte VARCHAR(100) NOT NULL,
    est_desactivable    BOOLEAN      NOT NULL,
    CONSTRAINT ck_type_alerte_libelle CHECK (char_length(libelle_type_alerte) >= 1)
);

CREATE TABLE parametrer (
    id_utilisateur   UUID        NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    code_type_alerte VARCHAR(30) NOT NULL
        REFERENCES type_alerte (code_type_alerte),
    alerte_activee   BOOLEAN     NOT NULL DEFAULT TRUE,
    PRIMARY KEY (id_utilisateur, code_type_alerte)
);

-- Les alertes envoyées des quatre types désactivables (DD §9.3). Chaque type porte exactement ce dont il a besoin :
-- une catégorie, un mois et un seuil pour le budget ; un mois pour les suggestions ; un sac ; une connexion.
CREATE TABLE alerte (
    id_alerte        UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
    date_alerte      TIMESTAMPTZ NOT NULL DEFAULT now(),
    mois_alerte      DATE,
    seuil_alerte     SMALLINT,
    id_utilisateur   UUID        NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    code_type_alerte VARCHAR(30) NOT NULL
        REFERENCES type_alerte (code_type_alerte),
    id_categorie     UUID
        REFERENCES categorie (id_categorie) ON DELETE CASCADE,
    id_sac           UUID
        REFERENCES sac (id_sac) ON DELETE CASCADE,
    id_connexion     UUID
        REFERENCES connexion_bancaire (id_connexion) ON DELETE CASCADE,
    CONSTRAINT ck_alerte_mois CHECK (EXTRACT(DAY FROM mois_alerte) = 1),
    CONSTRAINT ck_alerte_seuil CHECK (seuil_alerte IN (80, 100)),
    CONSTRAINT ck_alerte_contenu CHECK (
        (code_type_alerte = 'budget_atteint'
            AND id_categorie IS NOT NULL AND mois_alerte IS NOT NULL AND seuil_alerte IS NOT NULL
            AND id_sac IS NULL AND id_connexion IS NULL)
        OR (code_type_alerte = 'nouvelle_suggestion'
            AND mois_alerte IS NOT NULL
            AND id_categorie IS NULL AND seuil_alerte IS NULL AND id_sac IS NULL AND id_connexion IS NULL)
        OR (code_type_alerte = 'objectif_sac_atteint'
            AND id_sac IS NOT NULL
            AND id_categorie IS NULL AND mois_alerte IS NULL AND seuil_alerte IS NULL AND id_connexion IS NULL)
        OR (code_type_alerte = 'autorisation_bancaire'
            AND id_connexion IS NOT NULL
            AND id_categorie IS NULL AND mois_alerte IS NULL AND seuil_alerte IS NULL AND id_sac IS NULL))
);

-- Une alerte ne part qu'une fois : par catégorie, mois et seuil ; par utilisateur et par mois ; par sac ; par connexion.
CREATE UNIQUE INDEX ux_alerte_budget ON alerte (id_categorie, mois_alerte, seuil_alerte)
    WHERE code_type_alerte = 'budget_atteint';
CREATE UNIQUE INDEX ux_alerte_suggestion ON alerte (id_utilisateur, mois_alerte)
    WHERE code_type_alerte = 'nouvelle_suggestion';
CREATE UNIQUE INDEX ux_alerte_sac ON alerte (id_sac)
    WHERE code_type_alerte = 'objectif_sac_atteint';
CREATE UNIQUE INDEX ux_alerte_autorisation ON alerte (id_connexion)
    WHERE code_type_alerte = 'autorisation_bancaire';

CREATE TABLE demande_support (
    id_demande      UUID          PRIMARY KEY DEFAULT gen_random_uuid(),
    message_demande VARCHAR(5000) NOT NULL,
    email_contact   VARCHAR(254),
    statut_demande  VARCHAR(10)   NOT NULL DEFAULT 'envoyee',
    date_demande    TIMESTAMPTZ   NOT NULL DEFAULT now(),
    id_utilisateur  UUID
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    CONSTRAINT ck_demande_message CHECK (char_length(message_demande) >= 1),
    CONSTRAINT ck_demande_contact CHECK (id_utilisateur IS NOT NULL OR email_contact IS NOT NULL),
    CONSTRAINT ck_demande_statut CHECK (statut_demande IN ('envoyee', 'en_cours', 'resolue'))
);

CREATE TABLE reponse_support (
    id_reponse      UUID          PRIMARY KEY DEFAULT gen_random_uuid(),
    contenu_reponse VARCHAR(5000) NOT NULL,
    date_reponse    TIMESTAMPTZ   NOT NULL DEFAULT now(),
    id_demande      UUID          NOT NULL
        REFERENCES demande_support (id_demande) ON DELETE CASCADE,
    CONSTRAINT ck_reponse_contenu CHECK (char_length(contenu_reponse) >= 1)
);

-- La file d'e-mails (DD §9.4) : aucun secret, chaque lien est créé au moment de l'envoi. Seule une récupération garde
-- l'adresse IP de sa demande : son résultat va au journal de sécurité avec elle. Une récupération ne vise aucun
-- compte : elle entre dans la file avant de savoir si l'adresse en a un. Une réponse au support n'en vise pas non
-- plus : elle part à l'adresse lue dans sa demande au moment de l'envoi. L'e-mail d'effacement n'en vise plus : il
-- entre dans la file avec l'effacement du compte. Tout autre e-mail vise un compte. Seuls la récupération, le lien
-- vers la nouvelle adresse, l'avis à l'ancienne et l'e-mail d'effacement gardent une adresse, en minuscules comme
-- celle du compte. Un e-mail d'alerte, et lui seul, est lié à son alerte ; une réponse au support, et elle seule, à
-- sa réponse.
CREATE TABLE demande_email (
    id_demande_email      UUID         PRIMARY KEY DEFAULT gen_random_uuid(),
    type_demande_email    VARCHAR(30)  NOT NULL,
    adresse_email_demande VARCHAR(254),
    adresse_ip_demande    INET,
    date_demande_email    TIMESTAMPTZ  NOT NULL DEFAULT now(),
    nb_essais_envoi       SMALLINT     NOT NULL DEFAULT 0,
    date_prochain_essai   TIMESTAMPTZ  NOT NULL DEFAULT now(),
    id_utilisateur        UUID
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    id_alerte             UUID         UNIQUE
        REFERENCES alerte (id_alerte) ON DELETE CASCADE,
    id_reponse            UUID         UNIQUE
        REFERENCES reponse_support (id_reponse) ON DELETE CASCADE,
    CONSTRAINT ck_demande_email_type CHECK (type_demande_email IN (
        'recuperation_mdp', 'deblocage', 'changement_email', 'avis_ancienne_adresse',
        'nouvel_appareil', 'changement_mdp', 'desactivation_double_auth', 'utilisation_code_secours',
        'lien_double_auth', 'reponse_support', 'alerte', 'demande_suppression', 'annulation_suppression',
        'effacement_compte', 'lien_inscription', 'avis_inscription')),
    CONSTRAINT ck_demande_email_essais CHECK (nb_essais_envoi BETWEEN 0 AND 5),
    CONSTRAINT ck_demande_email_compte CHECK (
        (type_demande_email IN ('recuperation_mdp', 'reponse_support', 'effacement_compte')) = (id_utilisateur IS NULL)),
    CONSTRAINT ck_demande_email_adresse CHECK (
        (type_demande_email IN ('recuperation_mdp', 'changement_email', 'avis_ancienne_adresse', 'effacement_compte'))
        = (adresse_email_demande IS NOT NULL)),
    CONSTRAINT ck_demande_email_minuscules CHECK (adresse_email_demande = lower(adresse_email_demande)),
    CONSTRAINT ck_demande_email_alerte CHECK ((type_demande_email = 'alerte') = (id_alerte IS NOT NULL)),
    CONSTRAINT ck_demande_email_reponse CHECK (
        (type_demande_email = 'reponse_support') = (id_reponse IS NOT NULL)),
    CONSTRAINT ck_demande_email_ip CHECK (
        adresse_ip_demande IS NULL OR type_demande_email = 'recuperation_mdp')
);

-- 5. Index sur les clés étrangères et les recherches fréquentes

CREATE INDEX ix_code_secours_utilisateur ON code_secours (id_utilisateur);
CREATE INDEX ix_jeton_utilisateur ON jeton (id_utilisateur);
CREATE INDEX ix_appareil_utilisateur ON appareil (id_utilisateur);
CREATE INDEX ix_session_utilisateur ON session (id_utilisateur);
CREATE INDEX ix_evenement_utilisateur ON evenement_securite (id_utilisateur);
CREATE INDEX ix_evenement_vise ON evenement_securite (id_utilisateur_vise);
CREATE INDEX ix_evenement_date ON evenement_securite (date_evenement);
CREATE INDEX ix_connexion_utilisateur ON connexion_bancaire (id_utilisateur);
CREATE INDEX ix_categorie_utilisateur ON categorie (id_utilisateur);
CREATE INDEX ix_transaction_compte_date ON transaction (id_compte, date_transaction);
CREATE INDEX ix_transaction_categorie ON transaction (id_categorie);
CREATE INDEX ix_regle_categorie ON regle_classement (id_categorie);
CREATE INDEX ix_sac_utilisateur ON sac (id_utilisateur);
CREATE INDEX ix_suggestion_utilisateur ON suggestion (id_utilisateur);
CREATE INDEX ix_suggestion_categorie ON suggestion (id_categorie);
CREATE INDEX ix_mouvement_depart ON mouvement_sac (id_sac_depart);
CREATE INDEX ix_mouvement_arrivee ON mouvement_sac (id_sac_arrivee);
CREATE INDEX ix_alerte_utilisateur ON alerte (id_utilisateur);
CREATE INDEX ix_alerte_categorie ON alerte (id_categorie);
CREATE INDEX ix_alerte_sac ON alerte (id_sac);
CREATE INDEX ix_alerte_connexion ON alerte (id_connexion);
CREATE INDEX ix_demande_utilisateur ON demande_support (id_utilisateur);
CREATE INDEX ix_demande_statut_date ON demande_support (statut_demande, date_demande);
CREATE INDEX ix_reponse_demande ON reponse_support (id_demande);
CREATE INDEX ix_demande_email_utilisateur ON demande_email (id_utilisateur);
CREATE INDEX ix_demande_email_essai ON demande_email (date_prochain_essai);
CREATE INDEX ix_connexion_attente_utilisateur ON connexion_attente (id_utilisateur);
CREATE INDEX ix_connexion_attente_expiration ON connexion_attente (date_expiration_attente);
CREATE INDEX ix_secret_attente_expiration ON secret_attente (date_expiration_secret);
CREATE INDEX ix_autorisation_attente_utilisateur ON autorisation_attente (id_utilisateur);
CREATE INDEX ix_autorisation_attente_connexion ON autorisation_attente (id_connexion_renouvelee);
CREATE INDEX ix_autorisation_attente_expiration ON autorisation_attente (date_expiration_state);
CREATE INDEX ix_essai_limite_cle_date ON essai_limite (cle_limite, date_essai);
CREATE INDEX ix_essai_limite_date ON essai_limite (date_essai);

-- 6. Données de référence : les 10 types d'alerte (GR Notif)

INSERT INTO type_alerte (code_type_alerte, libelle_type_alerte, est_desactivable) VALUES
    ('budget_atteint',            'Budget d''une catégorie atteint',             TRUE),
    ('nouvelle_suggestion',       'Nouvelle suggestion d''épargne',              TRUE),
    ('objectif_sac_atteint',      'Objectif d''un sac atteint',                  TRUE),
    ('autorisation_bancaire',     'Autorisation bancaire à renouveler',          TRUE),
    ('nouvel_appareil',           'Connexion depuis un nouvel appareil',         FALSE),
    ('compte_bloque',             'Compte bloqué',                               FALSE),
    ('changement_mdp',            'Changement de mot de passe',                  FALSE),
    ('changement_email',          'Changement d''adresse e-mail',                FALSE),
    ('desactivation_double_auth', 'Désactivation de la double authentification', FALSE),
    ('utilisation_code_secours',  'Utilisation d''un code de secours',           FALSE);

-- 7. Déclencheurs

-- GR Sacs : supprimer un sac remet son montant dans l'argent disponible.
-- Ses mouvements avec l'argent disponible disparaissent ; ceux avec un autre sac
-- gardent l'autre sac (ON DELETE SET NULL), dont le solde ne change donc pas.
-- Comme toutes les fonctions de ce script, elle cherche les tables temporaires en dernier et nomme le schéma de chaque
-- table : une table temporaire de l'application ne peut pas prendre la place d'une vraie table.
CREATE FUNCTION fn_sac_avant_suppression() RETURNS trigger LANGUAGE plpgsql
    SET search_path = public, pg_temp AS $$
BEGIN
    DELETE FROM public.mouvement_sac
    WHERE (id_sac_depart = OLD.id_sac AND id_sac_arrivee IS NULL)
       OR (id_sac_arrivee = OLD.id_sac AND id_sac_depart IS NULL);
    RETURN OLD;
END;
$$;

CREATE TRIGGER tg_sac_avant_suppression
    BEFORE DELETE ON sac
    FOR EACH ROW EXECUTE FUNCTION fn_sac_avant_suppression();

-- GR Suppression : effacement définitif d'un compte utilisateur.
-- Les mouvements de ses sacs sont supprimés avant les sacs eux-mêmes, et ses
-- événements du journal perdent l'adresse IP (l'identifiant part avec ON DELETE SET NULL).
-- SECURITY DEFINER : la fonction a les droits du propriétaire du script, car l'application
-- ne peut pas modifier le journal elle-même (section 8). Elle cherche les tables temporaires
-- en dernier, et nomme le schéma de chaque table : une table temporaire de l'application ne
-- peut donc ni prendre la place d'une vraie table, ni faire exécuter son code avec ces droits.
CREATE FUNCTION fn_utilisateur_avant_suppression() RETURNS trigger LANGUAGE plpgsql
    SECURITY DEFINER SET search_path = public, pg_temp AS $$
BEGIN
    DELETE FROM public.mouvement_sac m
    USING public.sac s
    WHERE s.id_utilisateur = OLD.id_utilisateur
      AND s.id_sac IN (m.id_sac_depart, m.id_sac_arrivee);

    UPDATE public.evenement_securite
    SET adresse_ip_evenement = NULL
    WHERE id_utilisateur = OLD.id_utilisateur;

    RETURN OLD;
END;
$$;

CREATE TRIGGER tg_utilisateur_avant_suppression
    BEFORE DELETE ON utilisateur
    FOR EACH ROW EXECUTE FUNCTION fn_utilisateur_avant_suppression();

-- GR Notif : les alertes de sécurité ne peuvent pas être désactivées.
CREATE FUNCTION fn_parametrer_controle() RETURNS trigger LANGUAGE plpgsql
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

CREATE TRIGGER tg_parametrer_controle
    BEFORE INSERT OR UPDATE ON parametrer
    FOR EACH ROW EXECUTE FUNCTION fn_parametrer_controle();

-- SS §11 : le journal de sécurité est conservé un an. L'application ne peut pas effacer le journal elle-même
-- (section 8) : cette fonction, qu'elle appelle chaque jour, efface seulement les événements de plus d'un an,
-- et renvoie leur nombre. SECURITY DEFINER : la fonction a les droits du propriétaire du script. Comme la fonction
-- précédente, elle cherche les tables temporaires en dernier et nomme le schéma de sa table.
CREATE FUNCTION fn_effacer_vieux_evenements() RETURNS integer LANGUAGE plpgsql
    SECURITY DEFINER SET search_path = public, pg_temp AS $$
DECLARE
    nb_effaces integer;
BEGIN
    DELETE FROM public.evenement_securite
    WHERE date_evenement < now() - interval '1 year';

    GET DIAGNOSTICS nb_effaces = ROW_COUNT;
    RETURN nb_effaces;
END;
$$;

-- SS §8 : le rôle d'un utilisateur ne change que par cette fonction, lancée avec un compte administrateur de
-- PostgreSQL. Elle ne donne aucun droit de plus : elle s'exécute avec les droits de celui qui la lance, et
-- l'application ne peut pas la lancer (section 8). Elle refuse un compte non confirmé et un rôle que le compte a
-- déjà, et écrit le changement au journal de sécurité.
CREATE FUNCTION fn_changer_role(adresse VARCHAR, nouveau_role VARCHAR) RETURNS void LANGUAGE plpgsql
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

-- 8. Utilisateur de base de données de l'application (SS §7)
-- Il lit et écrit les données, mais ne peut ni supprimer de table ni modifier
-- les types d'alerte. Son mot de passe se définit à part, jamais dans ce script.
-- Il ne peut ni choisir ni changer le rôle d'un utilisateur : le rôle administrateur
-- ne s'attribue que depuis le serveur, par la fonction fn_changer_role lancée avec un compte
-- administrateur de PostgreSQL (SS §8 et §14). Il ne peut pas lancer cette fonction.
-- Il ne peut qu'ajouter des événements au journal de sécurité, jamais les modifier
-- ni les effacer (SS §11). Seule la fonction fn_effacer_vieux_evenements efface ceux de plus d'un an.
-- Il ne crée aucun objet dans le schéma public : une table ou une fonction à lui pourrait y cacher du code. PostgreSQL 15
-- retire déjà ce droit à tous les rôles ; la révocation ci-dessous le retire aussi avec PostgreSQL 13 et 14.

CREATE ROLE walletflow_app LOGIN;
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA public TO walletflow_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO walletflow_app;
REVOKE INSERT, UPDATE, DELETE ON type_alerte FROM walletflow_app;
REVOKE UPDATE, DELETE ON evenement_securite FROM walletflow_app;
REVOKE INSERT, UPDATE ON utilisateur FROM walletflow_app;
GRANT INSERT (
    id_utilisateur, email_utilisateur, mot_de_passe_hash, nom_utilisateur, prenom_utilisateur,
    email_confirme, double_auth_activee, secret_totp_chiffre, canal_notification,
    nb_tentatives_echouees, nb_blocages, date_fin_blocage, date_demande_suppression,
    version_cgu_acceptee, date_acceptation_cgu)
    ON utilisateur TO walletflow_app;
GRANT UPDATE (
    email_utilisateur, mot_de_passe_hash, nom_utilisateur, prenom_utilisateur,
    email_confirme, double_auth_activee, secret_totp_chiffre, canal_notification,
    nb_tentatives_echouees, nb_blocages, date_fin_blocage, date_demande_suppression,
    dernier_mois_suggestions, dernier_pas_totp, version_cgu_acceptee, date_acceptation_cgu)
    ON utilisateur TO walletflow_app;
REVOKE EXECUTE ON FUNCTION fn_effacer_vieux_evenements() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION fn_effacer_vieux_evenements() TO walletflow_app;
REVOKE EXECUTE ON FUNCTION fn_changer_role(VARCHAR, VARCHAR) FROM PUBLIC;
REVOKE UPDATE ON essai_limite FROM walletflow_app;
REVOKE EXECUTE ON FUNCTION fn_compter_essai(CHAR, TIMESTAMPTZ, INTERVAL, INTEGER) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION fn_compter_essai(CHAR, TIMESTAMPTZ, INTERVAL, INTEGER) TO walletflow_app;

COMMIT;
