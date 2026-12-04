# MPD (Modèle physique de données)

Ce modèle physique de données (MPD) traduit le MLD (`mld.md`) pour PostgreSQL 13 ou une version plus récente. Il contient le script SQL de création de la base.

Le choix de PostgreSQL ne vient pas des règles de gestion : il a été fait au moment de rédiger ce MPD.


## 1. Choix physiques

### 1.1 Types

| Dictionnaire              | PostgreSQL         | Utilisation                                                                                   |
|---------------------------|--------------------|-----------------------------------------------------------------------------------------------|
| AN 36 (UUID)              | UUID               | Identifiants, générés par `gen_random_uuid()`                                                 |
| AN n                      | VARCHAR(n)         | Textes                                                                                        |
| AN 64 (empreinte SHA-256) | CHAR(64)           | `empreinte_jeton`, `jeton_appareil`                                                           |
| AN 45 (adresse IP)        | INET               | `adresse_ip_evenement`, format IPv4 ou IPv6 vérifié                                           |
| N (montant, 10 chiffres)  | INTEGER            | Montants en centimes                                                                          |
| N 1, N 3                  | SMALLINT           | `nb_essais_envoi`, `nb_essais_jeton`, `seuil_alerte`                                          |
| N 19 (référence)          | BIGINT             | `montant_reference`, en centimes : une somme du mois, qui peut dépasser un montant            |
| D                         | DATE               | `date_transaction`, `mois_suggestion`, `mois_economie`                                        |
| DH                        | TIMESTAMPTZ        | Dates et heures, avec fuseau horaire                                                          |
| B                         | BOOLEAN            | Booléens                                                                                      |
| Liste de valeurs          | VARCHAR(n) + CHECK | Codes courts (`role_utilisateur`, statuts…)                                                   |

Les montants tiennent dans un INTEGER : le dictionnaire les limite à 1 000 000 000 centimes en valeur absolue. Les sommes (solde total, totaux d'une catégorie) sont calculées par PostgreSQL en BIGINT, sans risque de dépassement.

### 1.2 Nommage

- Tables et colonnes : les noms du MLD, en minuscules.
- Contraintes : `ck_` pour une vérification (CHECK), `ix_` pour un index, `ux_` pour un index unique, `fn_` et `tg_` pour les fonctions et les déclencheurs.

### 1.3 Suppressions

| Clé étrangère                             | ON DELETE           | Raison                                               |
|-------------------------------------------|---------------------|------------------------------------------------------|
| Vers utilisateur, sauf le journal         | CASCADE             | Effacement définitif du compte                       |
| evenement_securite.id_utilisateur         | SET NULL            | Événements gardés, sans identifiant                  |
| evenement_securite.id_utilisateur_vise    | SET NULL            | Événement gardé, sans le compte visé                 |
| compte_bancaire.id_connexion              | CASCADE             | Comptes supprimés avec leur connexion                |
| transaction.id_compte                     | CASCADE             | Transactions supprimées avec leur compte             |
| transaction.id_categorie                  | NO ACTION, différée | Transactions déplacées dans « Autres » avant         |
| regle_classement (catégorie, utilisateur) | CASCADE             | Une règle n'a plus d'objet sans sa catégorie         |
| autorisation_attente (connexion)          | CASCADE             | Le renouvellement n'a plus d'objet sans sa connexion |
| suggestion.id_categorie                   | SET NULL            | Les économies déjà réalisées restent comptées        |
| economie_realisee.id_suggestion           | CASCADE             | Une économie suit sa stratégie                       |
| reponse_support.id_demande                | CASCADE             | Les réponses suivent leur demande                    |
| parametrer.code_type_alerte               | NO ACTION           | Les types d'alerte forment une liste fixe            |
| alerte.code_type_alerte                   | NO ACTION           | Les types d'alerte forment une liste fixe            |
| alerte (catégorie, connexion)             | CASCADE             | Une alerte n'a plus d'objet sans ce qu'elle vise     |
| demande_email.id_alerte                   | CASCADE             | L'e-mail d'une alerte effacée ne part plus           |
| demande_email.id_reponse                  | CASCADE             | L'e-mail d'une réponse effacée ne part plus          |

Ces choix appliquent les règles de gestion sur la suppression d'un compte, la déconnexion d'une banque, la suppression d'une catégorie (GR Suppression, GR Comptes, GR Dépenses, GR Stratégies), ainsi que la liste des données effacées de la stratégie de sécurité (SS §7).

La clé `transaction.id_categorie` n'est vérifiée qu'à la fin de la transaction SQL (`DEFERRABLE INITIALLY DEFERRED`). Ainsi, la suppression d'un compte utilisateur, qui efface en même temps ses catégories et ses transactions, ne dépend pas de l'ordre dans lequel PostgreSQL les supprime.


## 2. Script SQL

```sql
-- WalletFlow : création de la base (PostgreSQL 13 ou plus)
-- À exécuter sur une base vide, avec un compte administrateur de PostgreSQL.

BEGIN;

-- 1. Utilisateur et sécurité du compte (GR Auth, GR Perso, SS §2, §3, §11)

-- Chaque profil est relié à un compte Keycloak, qui garde le mot de passe, la confirmation de l'adresse, la double
-- authentification et le blocage (SS §2 et §3).
CREATE TABLE utilisateur (
    id_utilisateur           UUID         PRIMARY KEY DEFAULT gen_random_uuid(),
    email_utilisateur        VARCHAR(254) NOT NULL,
    nom_utilisateur          VARCHAR(50),
    prenom_utilisateur       VARCHAR(50),
    role_utilisateur         VARCHAR(20)  NOT NULL DEFAULT 'utilisateur',
    canal_notification       VARCHAR(10)  NOT NULL DEFAULT 'email',
    date_demande_suppression TIMESTAMPTZ,
    dernier_mois_suggestions DATE,
    version_cgu_acceptee     VARCHAR(20),
    date_acceptation_cgu     TIMESTAMPTZ,
    sujet_keycloak           UUID         NOT NULL UNIQUE,
    date_alerte_code_secours TIMESTAMPTZ,
    CONSTRAINT ck_utilisateur_email CHECK (email_utilisateur = lower(email_utilisateur)),
    CONSTRAINT ck_utilisateur_nom CHECK (char_length(nom_utilisateur) >= 1),
    CONSTRAINT ck_utilisateur_prenom CHECK (char_length(prenom_utilisateur) >= 1),
    CONSTRAINT ck_utilisateur_role CHECK (role_utilisateur IN ('utilisateur', 'administrateur')),
    CONSTRAINT ck_utilisateur_canal CHECK (
        canal_notification IN ('email', 'telephone', 'les_deux')),
    CONSTRAINT ck_utilisateur_mois_suggestions CHECK (EXTRACT(DAY FROM dernier_mois_suggestions) = 1),
    CONSTRAINT ck_utilisateur_version_cgu CHECK (char_length(version_cgu_acceptee) >= 1),
    CONSTRAINT ck_utilisateur_cgu CHECK ((version_cgu_acceptee IS NULL) = (date_acceptation_cgu IS NULL))
);

-- L'adresse d'un profil n'est qu'une copie de celle de Keycloak (décision D9) : deux copies peuvent la porter un moment, quand
-- deux comptes l'échangent. Elle n'est donc pas unique.
CREATE INDEX ix_utilisateur_email ON utilisateur (email_utilisateur);

CREATE TABLE jeton (
    id_jeton               UUID         PRIMARY KEY DEFAULT gen_random_uuid(),
    type_jeton             VARCHAR(30)  NOT NULL,
    empreinte_jeton        CHAR(64)     NOT NULL UNIQUE,
    date_expiration_jeton  TIMESTAMPTZ  NOT NULL,
    date_utilisation_jeton TIMESTAMPTZ,
    nb_essais_jeton        SMALLINT     NOT NULL DEFAULT 0,
    id_utilisateur         UUID         NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    CONSTRAINT ck_jeton_type CHECK (type_jeton IN ('desactivation_double_auth')),
    CONSTRAINT ck_jeton_essais CHECK (nb_essais_jeton BETWEEN 0 AND 5),
    CONSTRAINT ck_jeton_essais_type CHECK (nb_essais_jeton = 0 OR type_jeton IN ('desactivation_double_auth'))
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
        'changement_email', 'activation_double_auth', 'desactivation_double_auth', 'retrait_passkey',
        'connexion_banque', 'deconnexion_banque', 'export_donnees', 'demande_suppression', 'annulation_suppression',
        'action_admin', 'changement_role', 'acces_refuse')),
    CONSTRAINT ck_evenement_resultat CHECK (resultat_evenement IN ('succes', 'echec')),
    CONSTRAINT ck_evenement_vise CHECK (type_evenement = 'action_admin' OR id_utilisateur_vise IS NULL)
);

-- Les essais comptés par les limites de débit (SS §6), dans une fenêtre glissante. La clé est une empreinte : la table ne
-- garde ni adresse IP ni adresse e-mail. Les essais de plus d'un jour sont effacés chaque jour.
CREATE TABLE essai_limite (
    id_essai   BIGINT      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    cle_limite CHAR(64)    NOT NULL,
    date_essai TIMESTAMPTZ NOT NULL
);

-- Les écritures d'un même utilisateur dans un même domaine passent une par une : chacune réécrit la ligne de son domaine,
-- et la seconde de deux écritures simultanées recommence sur les données à jour (stratégies d'économies, demandes de support).
CREATE TABLE verrou_utilisateur (
    id_utilisateur UUID        NOT NULL
        REFERENCES utilisateur (id_utilisateur) ON DELETE CASCADE,
    domaine_verrou VARCHAR(10) NOT NULL,
    version_verrou BIGINT      NOT NULL DEFAULT 0,
    PRIMARY KEY (id_utilisateur, domaine_verrou),
    CONSTRAINT ck_verrou_domaine CHECK (domaine_verrou IN ('strategies', 'support'))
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

-- 3. Stratégies d'économies (GR Stratégies)

-- Une stratégie d'économies a pour nom technique « suggestion ». Sa référence, figée au calcul, sert à mesurer ses économies :
-- pour un dépassement, la dépense de la catégorie pendant le mois évalué ; pour l'épargne du mois, l'épargne de ce mois.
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
    montant_reference      BIGINT,
    CONSTRAINT ck_suggestion_regle CHECK (regle_suggestion IN ('depassement_categorie', 'epargne_insuffisante')),
    CONSTRAINT ck_suggestion_mois CHECK (EXTRACT(DAY FROM mois_suggestion) = 1),
    CONSTRAINT ck_suggestion_economie CHECK (economie_mensuelle BETWEEN 1 AND 1000000000),
    CONSTRAINT ck_suggestion_statut CHECK (
        statut_suggestion IN ('proposee', 'acceptee', 'ignoree')),
    CONSTRAINT ck_suggestion_categorie CHECK (
        id_categorie IS NULL OR regle_suggestion = 'depassement_categorie'),
    CONSTRAINT ck_suggestion_date_statut CHECK (
        (statut_suggestion = 'proposee') = (date_statut_suggestion IS NULL)),
    CONSTRAINT ck_suggestion_reference CHECK (
        montant_reference IS NULL OR regle_suggestion <> 'depassement_categorie' OR montant_reference >= economie_mensuelle)
);

-- Une seule suggestion par mois pour une même catégorie dépassée, et une seule pour l'autre règle.
-- Une suggestion acceptée dont la catégorie est supprimée n'a plus de catégorie : elle sort de la première unicité,
-- et la suppression de la catégorie ne peut pas échouer sur deux suggestions du même mois.
CREATE UNIQUE INDEX ux_suggestion_categorie_mois ON suggestion (id_utilisateur, id_categorie, mois_suggestion)
    WHERE regle_suggestion = 'depassement_categorie';
CREATE UNIQUE INDEX ux_suggestion_regle_mois ON suggestion (id_utilisateur, regle_suggestion, mois_suggestion)
    WHERE regle_suggestion <> 'depassement_categorie';

-- Ce qu'une stratégie acceptée a fait économiser pendant un des 3 mois qui suivent son mois évalué : une ligne par mois mesuré,
-- de 0 à l'économie de la stratégie, que l'application vérifie.
CREATE TABLE economie_realisee (
    id_suggestion    UUID    NOT NULL
        REFERENCES suggestion (id_suggestion) ON DELETE CASCADE,
    mois_economie    DATE    NOT NULL,
    montant_economie INTEGER NOT NULL,
    PRIMARY KEY (id_suggestion, mois_economie),
    CONSTRAINT ck_economie_mois CHECK (EXTRACT(DAY FROM mois_economie) = 1),
    CONSTRAINT ck_economie_montant CHECK (montant_economie BETWEEN 0 AND 1000000000)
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

-- Les alertes envoyées des trois types désactivables (DD §9.3). Chaque type porte exactement ce dont il a besoin :
-- une catégorie, un mois et un seuil pour le budget ; un mois pour les stratégies ; une connexion.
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
    id_connexion     UUID
        REFERENCES connexion_bancaire (id_connexion) ON DELETE CASCADE,
    CONSTRAINT ck_alerte_mois CHECK (EXTRACT(DAY FROM mois_alerte) = 1),
    CONSTRAINT ck_alerte_seuil CHECK (seuil_alerte IN (80, 100)),
    CONSTRAINT ck_alerte_contenu CHECK (
        (code_type_alerte = 'budget_atteint'
            AND id_categorie IS NOT NULL AND mois_alerte IS NOT NULL AND seuil_alerte IS NOT NULL
            AND id_connexion IS NULL)
        OR (code_type_alerte = 'nouvelle_suggestion'
            AND mois_alerte IS NOT NULL
            AND id_categorie IS NULL AND seuil_alerte IS NULL AND id_connexion IS NULL)
        OR (code_type_alerte = 'autorisation_bancaire'
            AND id_connexion IS NOT NULL
            AND id_categorie IS NULL AND mois_alerte IS NULL AND seuil_alerte IS NULL))
);

-- Une alerte ne part qu'une fois : par catégorie, mois et seuil ; par utilisateur et par mois ; par connexion.
CREATE UNIQUE INDEX ux_alerte_budget ON alerte (id_categorie, mois_alerte, seuil_alerte)
    WHERE code_type_alerte = 'budget_atteint';
CREATE UNIQUE INDEX ux_alerte_suggestion ON alerte (id_utilisateur, mois_alerte)
    WHERE code_type_alerte = 'nouvelle_suggestion';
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

-- La file d'e-mails (DD §9.4) : aucun secret, chaque lien est créé au moment de l'envoi. Une réponse au support ne vise
-- aucun compte : elle part à l'adresse lue dans sa demande au moment de l'envoi. L'e-mail d'effacement n'en vise plus : il
-- entre dans la file avec l'effacement du compte. Tout autre e-mail vise un compte. Seuls l'avis à l'ancienne adresse et
-- l'e-mail d'effacement gardent une adresse, en minuscules comme celle du compte. Un e-mail d'alerte, et lui seul, est lié
-- à son alerte ; une réponse au support, et elle seule, à sa réponse.
CREATE TABLE demande_email (
    id_demande_email      UUID         PRIMARY KEY DEFAULT gen_random_uuid(),
    type_demande_email    VARCHAR(30)  NOT NULL,
    adresse_email_demande VARCHAR(254),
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
        'avis_ancienne_adresse', 'nouvel_appareil', 'desactivation_double_auth', 'utilisation_code_secours',
        'lien_double_auth', 'reponse_support', 'alerte', 'demande_suppression', 'annulation_suppression',
        'effacement_compte')),
    CONSTRAINT ck_demande_email_essais CHECK (nb_essais_envoi BETWEEN 0 AND 5),
    CONSTRAINT ck_demande_email_compte CHECK (
        (type_demande_email IN ('reponse_support', 'effacement_compte')) = (id_utilisateur IS NULL)),
    CONSTRAINT ck_demande_email_adresse CHECK (
        (type_demande_email IN ('avis_ancienne_adresse', 'effacement_compte')) = (adresse_email_demande IS NOT NULL)),
    CONSTRAINT ck_demande_email_minuscules CHECK (adresse_email_demande = lower(adresse_email_demande)),
    CONSTRAINT ck_demande_email_alerte CHECK ((type_demande_email = 'alerte') = (id_alerte IS NOT NULL)),
    CONSTRAINT ck_demande_email_reponse CHECK (
        (type_demande_email = 'reponse_support') = (id_reponse IS NOT NULL))
);

-- 5. Index sur les clés étrangères et les recherches fréquentes

CREATE INDEX ix_jeton_utilisateur ON jeton (id_utilisateur);
CREATE INDEX ix_appareil_utilisateur ON appareil (id_utilisateur);
CREATE INDEX ix_evenement_utilisateur ON evenement_securite (id_utilisateur);
CREATE INDEX ix_evenement_vise ON evenement_securite (id_utilisateur_vise);
CREATE INDEX ix_evenement_date ON evenement_securite (date_evenement);
CREATE INDEX ix_connexion_utilisateur ON connexion_bancaire (id_utilisateur);
CREATE INDEX ix_categorie_utilisateur ON categorie (id_utilisateur);
CREATE INDEX ix_transaction_compte_date ON transaction (id_compte, date_transaction);
CREATE INDEX ix_transaction_categorie ON transaction (id_categorie);
CREATE INDEX ix_regle_categorie ON regle_classement (id_categorie);
CREATE INDEX ix_suggestion_utilisateur ON suggestion (id_utilisateur);
CREATE INDEX ix_suggestion_categorie ON suggestion (id_categorie);
CREATE INDEX ix_alerte_utilisateur ON alerte (id_utilisateur);
CREATE INDEX ix_alerte_categorie ON alerte (id_categorie);
CREATE INDEX ix_alerte_connexion ON alerte (id_connexion);
CREATE INDEX ix_demande_utilisateur ON demande_support (id_utilisateur);
CREATE INDEX ix_demande_statut_date ON demande_support (statut_demande, date_demande);
CREATE INDEX ix_reponse_demande ON reponse_support (id_demande);
CREATE INDEX ix_demande_email_utilisateur ON demande_email (id_utilisateur);
CREATE INDEX ix_demande_email_essai ON demande_email (date_prochain_essai);
CREATE INDEX ix_autorisation_attente_utilisateur ON autorisation_attente (id_utilisateur);
CREATE INDEX ix_autorisation_attente_connexion ON autorisation_attente (id_connexion_renouvelee);
CREATE INDEX ix_autorisation_attente_expiration ON autorisation_attente (date_expiration_state);
CREATE INDEX ix_essai_limite_cle_date ON essai_limite (cle_limite, date_essai);
CREATE INDEX ix_essai_limite_date ON essai_limite (date_essai);

-- 6. Données de référence : les 9 types d'alerte (GR Notif)

INSERT INTO type_alerte (code_type_alerte, libelle_type_alerte, est_desactivable) VALUES
    ('budget_atteint',            'Budget d''une catégorie atteint',             TRUE),
    ('nouvelle_suggestion',       'Nouvelle stratégie d''économies',             TRUE),
    ('autorisation_bancaire',     'Autorisation bancaire à renouveler',          TRUE),
    ('nouvel_appareil',           'Connexion depuis un nouvel appareil',         FALSE),
    ('compte_bloque',             'Compte bloqué',                               FALSE),
    ('changement_mdp',            'Changement de mot de passe',                  FALSE),
    ('changement_email',          'Changement d''adresse e-mail',                FALSE),
    ('desactivation_double_auth', 'Désactivation de la double authentification', FALSE),
    ('utilisation_code_secours',  'Utilisation d''un code de secours',           FALSE);

-- 7. Déclencheurs

-- GR Suppression : effacement définitif d'un compte utilisateur.
-- Ses événements du journal perdent l'adresse IP (l'identifiant part avec ON DELETE SET NULL).
-- SECURITY DEFINER : la fonction a les droits du propriétaire du script, car l'application
-- ne peut pas modifier le journal elle-même (section 8). Elle cherche les tables temporaires
-- en dernier, et nomme le schéma de chaque table : une table temporaire de l'application ne
-- peut donc ni prendre la place d'une vraie table, ni faire exécuter son code avec ces droits.
CREATE FUNCTION fn_utilisateur_avant_suppression() RETURNS trigger LANGUAGE plpgsql
    SECURITY DEFINER SET search_path = public, pg_temp AS $$
BEGIN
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
-- l'application ne peut pas la lancer (section 8). Elle refuse un rôle que le compte a déjà, et écrit le changement au
-- journal de sécurité. Elle refuse aussi une adresse que portent plusieurs comptes : la copie de l'adresse d'un profil
-- Keycloak n'est pas unique (D9), et deviner le compte pourrait donner le rôle à quelqu'un d'autre.
CREATE FUNCTION fn_changer_role(adresse VARCHAR, nouveau_role VARCHAR) RETURNS void LANGUAGE plpgsql
    SET search_path = public, pg_temp AS $$
DECLARE
    compte      UUID;
    role_actuel VARCHAR;
BEGIN
    BEGIN
        SELECT id_utilisateur, role_utilisateur INTO STRICT compte, role_actuel
        FROM public.utilisateur
        WHERE email_utilisateur = lower(adresse)
        FOR UPDATE;
    EXCEPTION
        WHEN NO_DATA_FOUND THEN
            RAISE EXCEPTION 'Aucun compte n''utilise l''adresse %', adresse;
        WHEN TOO_MANY_ROWS THEN
            RAISE EXCEPTION 'Plusieurs comptes utilisent l''adresse % : aucun rôle ne change. Une adresse changée chez Keycloak se recopie au plus tard la nuit suivante.', adresse;
    END;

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
    id_utilisateur, email_utilisateur, nom_utilisateur, prenom_utilisateur, canal_notification, date_demande_suppression,
    version_cgu_acceptee, date_acceptation_cgu, sujet_keycloak)
    ON utilisateur TO walletflow_app;
GRANT UPDATE (
    email_utilisateur, nom_utilisateur, prenom_utilisateur, canal_notification, date_demande_suppression,
    dernier_mois_suggestions, version_cgu_acceptee, date_acceptation_cgu, date_alerte_code_secours)
    ON utilisateur TO walletflow_app;
REVOKE EXECUTE ON FUNCTION fn_effacer_vieux_evenements() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION fn_effacer_vieux_evenements() TO walletflow_app;
REVOKE EXECUTE ON FUNCTION fn_changer_role(VARCHAR, VARCHAR) FROM PUBLIC;
REVOKE UPDATE ON essai_limite FROM walletflow_app;
REVOKE EXECUTE ON FUNCTION fn_compter_essai(CHAR, TIMESTAMPTZ, INTERVAL, INTEGER) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION fn_compter_essai(CHAR, TIMESTAMPTZ, INTERVAL, INTEGER) TO walletflow_app;

COMMIT;
```


## 3. Qui vérifie quoi

**Vérifié par la base de données**
- Les valeurs possibles, les longueurs minimales et les bornes des montants (contraintes `ck_`).
- Chaque profil relié à un seul compte Keycloak (`sujet_keycloak`, obligatoire et unique) ; un seul type de lien, celui du support qui désactive la double authentification, dont les essais du mot de passe sont comptés, 5 au plus (`ck_jeton_type`, `ck_jeton_essais`, `ck_jeton_essais_type`).
- La version des CGU acceptées et sa date remplies ensemble (`ck_utilisateur_cgu`, `ck_utilisateur_version_cgu`).
- Une date de réponse d'une suggestion seulement après sa réponse (`ck_suggestion_date_statut`).
- Pour un dépassement, une référence au moins égale à l'économie (`ck_suggestion_reference`) ; une économie réalisée de 0 à 1 000 000 000 centimes, au premier jour d'un mois, une seule par stratégie et par mois (`ck_economie_montant`, `ck_economie_mois`, clé primaire).
- Une seule catégorie « Autres » par utilisateur (`ux_categorie_autres`).
- Une règle de classement qui appartient à l'utilisateur de sa catégorie, et un seul libellé par utilisateur (`fk_regle_categorie`, `ux_regle_libelle`).
- Une seule suggestion par règle et par mois, et par catégorie pour le dépassement (`ux_suggestion_categorie_mois`, `ux_suggestion_regle_mois`).
- Une alerte qui ne part qu'une fois, avec exactement ce que son type demande (`ux_alerte_budget`, `ux_alerte_suggestion`, `ux_alerte_autorisation`, `ck_alerte_contenu`).
- Une demande d'e-mail qui vise un compte, sauf une réponse au support ou l'e-mail d'effacement, qui n'en visent aucun, qui ne garde une adresse, en minuscules, que pour l'avis à l'ancienne adresse ou l'e-mail d'effacement, et qui n'est liée à une alerte que pour un e-mail d'alerte, et à une réponse que pour une réponse au support (`ck_demande_email_compte`, `ck_demande_email_adresse`, `ck_demande_email_minuscules`, `ck_demande_email_alerte`, `ck_demande_email_reponse`).
- Un compte visé seulement pour une action de l'administrateur (`ck_evenement_vise`).
- Chaque compte et chaque opération reçus de la banque, enregistrés une seule fois (`ux_compte_externe`, `ux_transaction_externe`).
- Une alerte non désactivable toujours activée (`tg_parametrer_controle`).
- L'effacement d'un compte utilisateur (`tg_utilisateur_avant_suppression` et les règles ON DELETE).
- Toutes les fonctions et tous les déclencheurs cherchent les tables temporaires en dernier et nomment le schéma de leurs tables (`SET search_path = public, pg_temp`) : une table temporaire de l'application ne peut ni prendre la place d'une vraie table, ni faire exécuter son code avec les droits du propriétaire du script (fonctions SECURITY DEFINER), ni faire désactiver une alerte de sécurité (`fn_parametrer_controle`).
- Les essais comptés par les limites de débit : `fn_compter_essai` compte un essai dans une fenêtre glissante, s'il en reste, un à la fois pour une même clé : deux requêtes simultanées, même sur deux instances de l'API, ne dépassent jamais une limite ensemble (SS §6). Seule l'empreinte de la limite et de ce qu'elle compte est gardée.
- Ce qui attend en base, effacé avec son compte : les autorisations bancaires commencées, dont la connexion renouvelée appartient au même utilisateur (`fk_autorisation_connexion`).
- Aucun objet créé par l'application dans le schéma `public` : ni table, ni fonction, ni type (section 8 du script, pour PostgreSQL 13 et 14 ; PostgreSQL 15 le fait déjà).
- Le mois des dernières stratégies et la date de la dernière alerte de code de secours, que l'application peut changer mais n'écrit jamais à la création du profil (droits de `walletflow_app`).
- Le rôle d'un utilisateur, que l'application ne peut ni choisir ni changer, et le journal de sécurité, auquel elle ne peut qu'ajouter des événements (droits de `walletflow_app`, section 8 du script). Seule la fonction `fn_effacer_vieux_evenements` efface les événements de plus d'un an. Le rôle ne change que par la fonction `fn_changer_role`, lancée avec le compte administrateur de PostgreSQL : elle refuse un compte qui a déjà ce rôle, et une adresse que portent plusieurs profils, et écrit le changement au journal (SS §8).

**Vérifié par l'application**
- L'appartenance au même utilisateur : la catégorie d'une transaction et son compte (SS §4).
- Une seule réponse par stratégie, et un calcul du mois qui ne la croise pas : chaque réponse et chaque calcul écrivent le verrou des stratégies de l'utilisateur (`verrou_utilisateur`, domaine `strategies`) en vérifiant sa version (`xmin`) ; de deux écritures simultanées, la seconde échoue et refait ses contrôles (SS §5). Les autres écritures du compte, comme un changement du canal des alertes, ne gênent pas ce verrou. Les demandes de support d'un utilisateur passent de même une par une (domaine `support`).
- Une économie réalisée seulement pour une stratégie acceptée, au plus égale à son économie mensuelle, et mesurée une fois pour chacun des 3 mois qui suivent son mois évalué (GR Stratégies).
- La catégorie « Autres » ni renommée ni supprimée, et les transactions d'une catégorie déplacées dans « Autres » avant sa suppression (GR Dépenses).
- La création des 8 catégories par défaut, dans la même transaction SQL que l'utilisateur (cardinalité 1,n de DISPOSER).
- Rien de l'identité : Keycloak garde et vérifie le mot de passe, la confirmation de l'adresse, la double authentification, les codes de secours et le blocage. L'API n'en lit que le jeton qu'il signe, et ce que donne son API d'administration (SS §2 et §3).
- Le plafond de 20 appareils par compte, le nouvel appareil de trop faisant oublier le moins récemment utilisé (SS §3).
- Les durées : expiration des jetons, oubli des appareils inutilisés depuis un an sauf le plus récent de chaque compte, mise à jour des comptes jusqu'à 4 fois par jour, rappel 7 jours avant la fin d'une autorisation bancaire, effacement des comptes 30 jours après la demande, effacement chez Keycloak des inscriptions non confirmées une fois leur lien expiré, effacement des demandes de support un an après leur envoi, avec leurs réponses, conservation du journal un an (la tâche appelle `fn_effacer_vieux_evenements`). Ce sont des tâches planifiées.
- Le calcul des stratégies une fois par mois, la pause de 30 jours après une stratégie ignorée, l'effacement des stratégies dépassées et la mesure des économies, au moment du calcul (GR Stratégies). Une stratégie ignorée est aussi effacée à la fin de sa pause par la tâche des stratégies, même sans calcul.
- Les alertes : la préférence de l'utilisateur, le passage des seuils de budget après chaque changement des dépenses du mois ou du budget, et l'effacement de l'alerte d'une connexion quand son autorisation est renouvelée (GR Notif, GR Dépenses, GR Comptes).
- La file d'e-mails : les essais d'envoi, 5 au plus (1 min, 5 min, 30 min, puis 2 h d'attente), et l'effacement d'une demande une fois l'e-mail parti. L'effacement des alertes de budget et de stratégie deux mois après leur mois, et le calcul des stratégies de chaque utilisateur à partir du 5, avec son alerte, sont des tâches planifiées (SS §7, §9).
- La révocation de l'autorisation chez le prestataire, quand l'utilisateur déconnecte une banque ou demande la suppression de son compte (GR Comptes, GR Suppression).
- Le support : une demande passe « en cours » à chaque réponse, même si elle était « résolue », et seul l'administrateur y répond ou la passe « résolue ». Chaque réponse part par e-mail, à l'adresse lue dans la demande au moment de l'envoi (GR Admin).
- L'administration : la double authentification activée pour l'administrateur, la recherche d'un compte par son adresse exacte seulement, et le lien qui désactive la double authentification. Ce lien ne sert que si le mot de passe n'a pas changé depuis au moins 7 jours, d'après la date que Keycloak en garde, et Keycloak ferme alors toutes les sessions du compte. Chaque essai du mot de passe y est enregistré avant sa vérification, en vérifiant la version du jeton (`xmin`) : même lancés en même temps, 5 essais au plus sont vérifiés (GR Admin, GR Auth).
- L'effacement de ce qui n'a plus cours : les autorisations bancaires expirées et les essais de plus d'un jour, par une tâche horaire.


## 4. Mise en place

1. Créer une base vide, puis y lancer `database/migrate.sh` avec un compte administrateur de PostgreSQL : les migrations de `database/migrations` y passent dans l'ordre, et donnent exactement le schéma de la section 2. Une base existante ne reçoit que ce qui lui manque. Une base créée avant cet outil par le script de la section 2 s'adopte une seule fois avec `database/migrate.sh --baseline`.
2. Définir le mot de passe de `walletflow_app` à part, par exemple avec `ALTER ROLE walletflow_app PASSWORD '…'`, et le ranger dans les secrets de l'application (SS §7).
3. Configurer l'application pour qu'elle se connecte avec `walletflow_app`, jamais avec le compte administrateur.
4. Une fois le compte du responsable créé chez Keycloak, et son profil créé dans l'application, lui donner le rôle d'administrateur avec le compte administrateur de PostgreSQL : `SELECT fn_changer_role('adresse du compte', 'administrateur');` (SS §8).
