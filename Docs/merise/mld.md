# MLD (Modèle logique de données)

| UTILISATEUR (users)      |
|--------------------------|
| **id_utilisateur**       |
| sub_keycloak             |
| email                    |
| version_cgu              |
| cgu_acceptees_le         |
| alertes_email            |
| cree_le                  |
| derniere_connexion_le    |
| inactivite_signalee_le   |
| suppression_demandee_le  |

| CLIENT_BANCAIRE (banking) |
|---------------------------|
| **#id_utilisateur**       |
| identifiant_fournisseur   |
| identifiant_externe       |
| cree_le                   |

| CONNEXION (banking)        |
|----------------------------|
| **id_connexion**           |
| #id_utilisateur            |
| identifiant_fournisseur    |
| code_banque                |
| nom_banque                 |
| etat                       |
| fin_consentement           |
| premier_import_fini_le     |
| derniere_synchro_le        |
| echecs_depuis              |
| actualisation_possible_le  |
| tentative_doublon_le       |
| synchro_bail_jusqu_au      |
| synchro_redemandee         |
| cree_le                    |

| COMPTE (banking)         |
|--------------------------|
| **id_compte**            |
| #id_connexion            |
| #id_utilisateur          |
| identifiant_fournisseur  |
| nom                      |
| type                     |
| devise                   |
| clos                     |
| curseur_transactions     |
| attente_plus_ancienne    |
| cree_le                  |

| PAIEMENT (ledger)        |
|--------------------------|
| **id_paiement**          |
| #id_compte               |
| #id_utilisateur          |
| #id_categorie            |
| identifiant_fournisseur  |
| date_operation           |
| montant                  |
| devise                   |
| libelle                  |
| cle_marchand             |
| nom_marchand             |
| montant_origine          |
| devise_origine           |
| categorie_fournisseur    |
| code_mcc                 |
| statut                   |
| source_categorie         |
| importe_le               |
| modifie_le               |

| CATEGORIE (ledger)       |
|--------------------------|
| **id_categorie**         |
| #id_utilisateur          |
| #id_parent               |
| code_systeme             |
| nom                      |
| couleur                  |
| cree_le                  |

| REGLE_CLASSEMENT (ledger) |
|---------------------------|
| **id_regle**              |
| #id_utilisateur           |
| #id_categorie             |
| cle_marchand              |
| nom_marchand              |
| cree_le                   |

| CHOIX_ATTENTE (ledger)   |
|--------------------------|
| **id_choix**             |
| #id_compte               |
| #id_utilisateur          |
| #id_categorie            |
| date_operation           |
| montant                  |
| devise                   |
| cle_marchand             |
| importe_le               |
| cree_le                  |

| ABONNEMENT (subscriptions) |
|----------------------------|
| **id_abonnement**          |
| #id_utilisateur            |
| cle_marchand               |
| nom                        |
| periodicite                |
| devise                     |
| montant_actuel             |
| dernier_paiement_le        |
| prochain_paiement_le       |
| decision                   |
| activite                   |
| alertes_prix               |
| detecte_le                 |

| PRELEVEMENT (subscriptions) |
|-----------------------------|
| **#id_paiement**            |
| #id_abonnement              |
| #id_utilisateur             |
| date_operation              |
| montant                     |

| ALERTE (notifications)   |
|--------------------------|
| **id_alerte**            |
| #id_utilisateur          |
| #id_abonnement           |
| #id_connexion            |
| type                     |
| cle_evenement            |
| nom_sujet                |
| montant_precedent        |
| montant                  |
| devise                   |
| date_precedente          |
| date_evenement           |
| cree_le                  |
| lue_le                   |

| Relation         | Clé étrangère                 | Référence                | Contrainte           |
|------------------|-------------------------------|--------------------------|----------------------|
| CLIENT_BANCAIRE  | id_utilisateur                | UTILISATEUR              | aucune, autre module |
| CONNEXION        | id_utilisateur                | CLIENT_BANCAIRE          | FK                   |
| COMPTE           | id_connexion, id_utilisateur  | CONNEXION                | FK, cascade          |
| PAIEMENT         | id_compte                     | COMPTE                   | aucune, autre module |
| PAIEMENT         | id_utilisateur                | UTILISATEUR              | aucune, autre module |
| PAIEMENT         | id_categorie                  | CATEGORIE                | FK + déclencheur     |
| CATEGORIE        | id_utilisateur                | UTILISATEUR              | aucune, autre module |
| CATEGORIE        | id_parent                     | CATEGORIE (id_categorie) | FK + déclencheur     |
| REGLE_CLASSEMENT | id_utilisateur                | UTILISATEUR              | aucune, autre module |
| REGLE_CLASSEMENT | id_categorie                  | CATEGORIE                | FK + déclencheur     |
| CHOIX_ATTENTE    | id_compte                     | COMPTE                   | aucune, autre module |
| CHOIX_ATTENTE    | id_utilisateur                | UTILISATEUR              | aucune, autre module |
| CHOIX_ATTENTE    | id_categorie                  | CATEGORIE                | FK + déclencheur     |
| ABONNEMENT       | id_utilisateur                | UTILISATEUR              | aucune, autre module |
| PRELEVEMENT      | id_paiement                   | PAIEMENT                 | aucune, autre module |
| PRELEVEMENT      | id_abonnement, id_utilisateur | ABONNEMENT               | FK, cascade          |
| ALERTE           | id_utilisateur                | UTILISATEUR              | aucune, autre module |
| ALERTE           | id_abonnement                 | ABONNEMENT               | aucune, autre module |
| ALERTE           | id_connexion                  | CONNEXION                | aucune, autre module |
