# MLD (Modèle logique de données)


| UTILISATEUR              | Clé    |
|--------------------------|--------|
| **id_utilisateur**       | PK     |
| email_utilisateur        | Unique |
| mot_de_passe_hash        |        |
| nom_utilisateur          |        |
| prenom_utilisateur       |        |
| role_utilisateur         |        |
| email_confirme           |        |
| double_auth_activee      |        |
| secret_totp_chiffre      |        |
| canal_notification       |        |
| nb_tentatives_echouees   |        |
| nb_blocages              |        |
| date_fin_blocage         |        |
| date_demande_suppression |        |
| dernier_mois_suggestions |        |
| dernier_pas_totp         |        |
| version_cgu_acceptee     |        |
| date_acceptation_cgu     |        |

| CODE_SECOURS                  | Clé              |
|-------------------------------|------------------|
| **id_code_secours**           | PK               |
| empreinte_code_secours        |                  |
| date_utilisation_code_secours |                  |
| #id_utilisateur               | FK → UTILISATEUR |

| JETON                  | Clé              |
|------------------------|------------------|
| **id_jeton**           | PK               |
| type_jeton             |                  |
| empreinte_jeton        | Unique           |
| date_expiration_jeton  |                  |
| date_utilisation_jeton |                  |
| nouvel_email           |                  |
| nb_essais_jeton        |                  |
| #id_utilisateur        | FK → UTILISATEUR |

| APPAREIL                         | Clé              |
|----------------------------------|------------------|
| **id_appareil**                  | PK               |
| jeton_appareil                   | Unique           |
| jeton_push                       |                  |
| date_derniere_connexion_appareil |                  |
| #id_utilisateur                  | FK → UTILISATEUR |

| SESSION                | Clé              |
|------------------------|------------------|
| **id_session**         | PK               |
| date_derniere_activite |                  |
| date_creation_session  |                  |
| #id_utilisateur        | FK → UTILISATEUR |

| EVENEMENT_SECURITE   | Clé                           |
|----------------------|-------------------------------|
| **id_evenement**     | PK                            |
| type_evenement       |                               |
| resultat_evenement   |                               |
| date_evenement       |                               |
| adresse_ip_evenement |                               |
| #id_utilisateur      | FK → UTILISATEUR, facultative |
| #id_utilisateur_vise | FK → UTILISATEUR, facultative |

| CONNEXION_BANCAIRE           | Clé              |
|------------------------------|------------------|
| **id_connexion**             | PK               |
| id_connexion_externe         | Unique           |
| nom_banque                   |                  |
| statut_connexion             |                  |
| date_expiration_autorisation |                  |
| date_mise_a_jour_fond        |                  |
| #id_utilisateur              | FK → UTILISATEUR |

| COMPTE_BANCAIRE   | Clé                       |
|-------------------|---------------------------|
| **id_compte**     | PK                        |
| id_compte_externe | Unique avec #id_connexion |
| nom_compte        |                           |
| solde_compte      |                           |
| date_solde        |                           |
| #id_connexion     | FK → CONNEXION_BANCAIRE   |

| CATEGORIE            | Clé                                    |
|----------------------|----------------------------------------|
| **id_categorie**     | PK                                     |
| nom_categorie        | Unique sans casse avec #id_utilisateur |
| budget_mensuel       |                                        |
| est_categorie_autres | Vrai une seule fois par utilisateur    |
| #id_utilisateur      | FK → UTILISATEUR                       |

| TRANSACTION            | Clé                    |
|------------------------|------------------------|
| **id_transaction**     | PK                     |
| id_transaction_externe | Unique avec #id_compte |
| date_transaction       |                        |
| libelle_transaction    |                        |
| montant_transaction    |                        |
| est_transfert_interne  |                        |
| #id_compte             | FK → COMPTE_BANCAIRE   |
| #id_categorie          | FK → CATEGORIE         |

| REGLE_CLASSEMENT        | Clé                                     |
|-------------------------|-----------------------------------------|
| **id_regle_classement** | PK                                      |
| libelle_regle           | Unique avec #id_utilisateur             |
| #id_categorie           | FK → CATEGORIE, avec #id_utilisateur    |
| #id_utilisateur         | FK → UTILISATEUR, celui de la catégorie |

| SAC              | Clé              |
|------------------|------------------|
| **id_sac**       | PK               |
| nom_sac          |                  |
| montant_objectif |                  |
| date_objectif    |                  |
| #id_utilisateur  | FK → UTILISATEUR |

| SUGGESTION             | Clé                                                                 |
|------------------------|---------------------------------------------------------------------|
| **id_suggestion**      | PK                                                                  |
| regle_suggestion       | Unique avec #id_utilisateur et mois_suggestion, sauf le dépassement |
| mois_suggestion        | Unique avec #id_utilisateur et #id_categorie pour le dépassement    |
| economie_mensuelle     |                                                                     |
| statut_suggestion      |                                                                     |
| date_statut_suggestion |                                                                     |
| #id_utilisateur        | FK → UTILISATEUR                                                    |
| #id_categorie          | FK → CATEGORIE, facultative                                         |

| MOUVEMENT_SAC     | Clé                                  |
|-------------------|--------------------------------------|
| **id_mouvement**  | PK                                   |
| montant_mouvement |                                      |
| date_mouvement    |                                      |
| #id_sac_depart    | FK → SAC, facultative                |
| #id_sac_arrivee   | FK → SAC, facultative                |
| #id_suggestion    | FK → SUGGESTION, facultative, unique |

| TYPE_ALERTE          | Clé |
|----------------------|-----|
| **code_type_alerte** | PK  |
| libelle_type_alerte  |     |
| est_desactivable     |     |

| PARAMETRER            | Clé                  |
|-----------------------|----------------------|
| **#id_utilisateur**   | PK, FK → UTILISATEUR |
| **#code_type_alerte** | PK, FK → TYPE_ALERTE |
| alerte_activee        |                      |

| ALERTE            | Clé                                                     |
|-------------------|---------------------------------------------------------|
| **id_alerte**     | PK                                                      |
| date_alerte       |                                                         |
| mois_alerte       | Unique avec #id_utilisateur pour une suggestion         |
| seuil_alerte      | Unique avec #id_categorie et mois_alerte pour un budget |
| #id_utilisateur   | FK → UTILISATEUR                                        |
| #code_type_alerte | FK → TYPE_ALERTE                                        |
| #id_categorie     | FK → CATEGORIE, facultative                             |
| #id_sac           | FK → SAC, facultative, unique                           |
| #id_connexion     | FK → CONNEXION_BANCAIRE, facultative, unique            |

| DEMANDE_EMAIL         | Clé                                       |
|-----------------------|-------------------------------------------|
| **id_demande_email**  | PK                                        |
| type_demande_email    |                                           |
| adresse_email_demande |                                           |
| adresse_ip_demande    |                                           |
| date_demande_email    |                                           |
| nb_essais_envoi       |                                           |
| date_prochain_essai   |                                           |
| #id_utilisateur       | FK → UTILISATEUR, facultative             |
| #id_alerte            | FK → ALERTE, facultative, unique          |
| #id_reponse           | FK → REPONSE_SUPPORT, facultative, unique |

| DEMANDE_SUPPORT | Clé                           |
|-----------------|-------------------------------|
| **id_demande**  | PK                            |
| message_demande |                               |
| email_contact   |                               |
| statut_demande  |                               |
| date_demande    |                               |
| #id_utilisateur | FK → UTILISATEUR, facultative |

| REPONSE_SUPPORT | Clé                  |
|-----------------|----------------------|
| **id_reponse**  | PK                   |
| contenu_reponse |                      |
| date_reponse    |                      |
| #id_demande     | FK → DEMANDE_SUPPORT |

| CONNEXION_ATTENTE           | Clé              |
|-----------------------------|------------------|
| **empreinte_jeton_attente** | PK               |
| empreinte_mdp_verifie       |                  |
| nb_codes_essayes            |                  |
| date_expiration_attente     |                  |
| #id_utilisateur             | FK → UTILISATEUR |

| SECRET_ATTENTE         | Clé                  |
|------------------------|----------------------|
| **#id_utilisateur**    | PK, FK → UTILISATEUR |
| secret_chiffre_attente |                      |
| date_expiration_secret |                      |

| AUTORISATION_ATTENTE     | Clé                                                        |
|--------------------------|------------------------------------------------------------|
| **empreinte_state**      | PK                                                         |
| nom_banque_attente       |                                                            |
| date_debut_attente       |                                                            |
| date_expiration_state    |                                                            |
| #id_connexion_renouvelee | FK → CONNEXION_BANCAIRE, avec #id_utilisateur, facultative |
| #id_utilisateur          | FK → UTILISATEUR                                           |

| ESSAI_LIMITE | Clé |
|--------------|-----|
| **id_essai** | PK  |
| cle_limite   |     |
| date_essai   |     |

| VERROU_UTILISATEUR  | Clé                  |
|---------------------|----------------------|
| **#id_utilisateur** | PK, FK → UTILISATEUR |
| **domaine_verrou**  | PK                   |
| version_verrou      |                      |

| Relation             | Clé étrangère           | Référence          | Obligatoire  | Association  |
|----------------------|-------------------------|--------------------|--------------|--------------|
| CODE_SECOURS         | id_utilisateur          | UTILISATEUR        | Oui          | OBTENIR      |
| JETON                | id_utilisateur          | UTILISATEUR        | Oui          | DEMANDER     |
| APPAREIL             | id_utilisateur          | UTILISATEUR        | Oui          | UTILISER     |
| SESSION              | id_utilisateur          | UTILISATEUR        | Oui          | OUVRIR       |
| EVENEMENT_SECURITE   | id_utilisateur          | UTILISATEUR        | Non          | TRACER       |
| EVENEMENT_SECURITE   | id_utilisateur_vise     | UTILISATEUR        | Non          | CONCERNER    |
| CONNEXION_BANCAIRE   | id_utilisateur          | UTILISATEUR        | Oui          | AUTORISER    |
| COMPTE_BANCAIRE      | id_connexion            | CONNEXION_BANCAIRE | Oui          | FOURNIR      |
| CATEGORIE            | id_utilisateur          | UTILISATEUR        | Oui          | DISPOSER     |
| TRANSACTION          | id_compte               | COMPTE_BANCAIRE    | Oui          | CONTENIR     |
| TRANSACTION          | id_categorie            | CATEGORIE          | Oui          | CLASSER      |
| REGLE_CLASSEMENT     | id_categorie            | CATEGORIE          | Oui          | VISER        |
| REGLE_CLASSEMENT     | id_utilisateur          | UTILISATEUR        | Oui          | VISER        |
| SAC                  | id_utilisateur          | UTILISATEUR        | Oui          | DETENIR      |
| SUGGESTION           | id_utilisateur          | UTILISATEUR        | Oui          | RECEVOIR     |
| SUGGESTION           | id_categorie            | CATEGORIE          | Non          | PORTER_SUR   |
| MOUVEMENT_SAC        | id_sac_depart           | SAC                | Non          | DEBITER      |
| MOUVEMENT_SAC        | id_sac_arrivee          | SAC                | Non          | CREDITER     |
| MOUVEMENT_SAC        | id_suggestion           | SUGGESTION         | Non (unique) | GENERER      |
| PARAMETRER           | id_utilisateur          | UTILISATEUR        | Oui          | PARAMETRER   |
| PARAMETRER           | code_type_alerte        | TYPE_ALERTE        | Oui          | PARAMETRER   |
| ALERTE               | id_utilisateur          | UTILISATEUR        | Oui          | PREVENIR     |
| ALERTE               | code_type_alerte        | TYPE_ALERTE        | Oui          | CORRESPONDRE |
| ALERTE               | id_categorie            | CATEGORIE          | Non          | SURVEILLER   |
| ALERTE               | id_sac                  | SAC                | Non (unique) | ATTEINDRE    |
| ALERTE               | id_connexion            | CONNEXION_BANCAIRE | Non (unique) | RAPPELER     |
| DEMANDE_EMAIL        | id_utilisateur          | UTILISATEUR        | Non          | ATTENDRE     |
| DEMANDE_EMAIL        | id_alerte               | ALERTE             | Non (unique) | ANNONCER     |
| DEMANDE_EMAIL        | id_reponse              | REPONSE_SUPPORT    | Non (unique) | TRANSMETTRE  |
| DEMANDE_SUPPORT      | id_utilisateur          | UTILISATEUR        | Non          | EMETTRE      |
| REPONSE_SUPPORT      | id_demande              | DEMANDE_SUPPORT    | Oui          | REPONDRE     |
| CONNEXION_ATTENTE    | id_utilisateur          | UTILISATEUR        | Oui          | PATIENTER    |
| SECRET_ATTENTE       | id_utilisateur          | UTILISATEUR        | Oui          | ACTIVER      |
| AUTORISATION_ATTENTE | id_utilisateur          | UTILISATEUR        | Oui          | COMMENCER    |
| AUTORISATION_ATTENTE | id_connexion_renouvelee | CONNEXION_BANCAIRE | Non          | RENOUVELER   |
| VERROU_UTILISATEUR   | id_utilisateur          | UTILISATEUR        | Oui          | VERROUILLER  |
