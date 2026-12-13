# MCD (Modèle conceptuel de données)

| UTILISATEUR              |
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

| CLIENT_BANCAIRE          |
|--------------------------|
| identifiant_fournisseur  |
| identifiant_externe      |
| cree_le                  |

| CONNEXION                  |
|----------------------------|
| **id_connexion**           |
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
| cree_le                    |

| COMPTE                   |
|--------------------------|
| **id_compte**            |
| identifiant_fournisseur  |
| nom                      |
| type                     |
| devise                   |
| clos                     |
| cree_le                  |

| PAIEMENT                 |
|--------------------------|
| **id_paiement**          |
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

| CATEGORIE                |
|--------------------------|
| **id_categorie**         |
| code_systeme             |
| nom                      |
| couleur                  |
| cree_le                  |

| REGLE_CLASSEMENT         |
|--------------------------|
| **id_regle**             |
| cle_marchand             |
| nom_marchand             |
| cree_le                  |

| CHOIX_ATTENTE            |
|--------------------------|
| **id_choix**             |
| date_operation           |
| montant                  |
| devise                   |
| cle_marchand             |
| importe_le               |
| cree_le                  |

| ABONNEMENT               |
|--------------------------|
| **id_abonnement**        |
| cle_marchand             |
| nom                      |
| periodicite              |
| devise                   |
| montant_actuel           |
| dernier_paiement_le      |
| prochain_paiement_le     |
| decision                 |
| activite                 |
| alertes_prix             |
| detecte_le               |

| PRELEVEMENT              |
|--------------------------|
| date_operation           |
| montant                  |

| ALERTE                   |
|--------------------------|
| **id_alerte**            |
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

| DISPOSER                                                     |
|--------------------------------------------------------------|
| UTILISATEUR 0,1 ───── 1,1 (R) CLIENT_BANCAIRE                |

| ETABLIR                                                      |
|--------------------------------------------------------------|
| CLIENT_BANCAIRE 0,n ───── 1,1 CONNEXION                      |

| FOURNIR                                                      |
|--------------------------------------------------------------|
| CONNEXION 1,n ───── 1,1 COMPTE                               |

| CONTENIR                                                     |
|--------------------------------------------------------------|
| COMPTE 0,n ───── 1,1 PAIEMENT                                |

| CLASSER                                                      |
|--------------------------------------------------------------|
| CATEGORIE 0,n ───── 1,1 PAIEMENT                             |

| CREER                                                        |
|--------------------------------------------------------------|
| UTILISATEUR 0,n ───── 0,1 CATEGORIE                          |

| SUBDIVISER                                                   |
|--------------------------------------------------------------|
| CATEGORIE (parente) 0,n ───── 0,1 CATEGORIE (sous-catégorie) |

| DEFINIR                                                      |
|--------------------------------------------------------------|
| UTILISATEUR 0,n ───── 1,1 REGLE_CLASSEMENT                   |

| VISER                                                        |
|--------------------------------------------------------------|
| CATEGORIE 0,n ───── 1,1 REGLE_CLASSEMENT                     |

| GARDER                                                       |
|--------------------------------------------------------------|
| COMPTE 0,n ───── 1,1 CHOIX_ATTENTE                           |

| CHOISIR                                                      |
|--------------------------------------------------------------|
| CATEGORIE 0,n ───── 1,1 CHOIX_ATTENTE                        |

| SUIVRE                                                       |
|--------------------------------------------------------------|
| UTILISATEUR 0,n ───── 1,1 ABONNEMENT                         |

| CONSTATER                                                    |
|--------------------------------------------------------------|
| ABONNEMENT 1,n ───── 1,1 PRELEVEMENT                         |

| CORRESPONDRE                                                 |
|--------------------------------------------------------------|
| PAIEMENT 0,1 ───── 1,1 (R) PRELEVEMENT                       |

| RECEVOIR                                                     |
|--------------------------------------------------------------|
| UTILISATEUR 0,n ───── 1,1 ALERTE                             |

| SIGNALER_ABONNEMENT                                          |
|--------------------------------------------------------------|
| ABONNEMENT 0,n ───── 0,1 ALERTE                              |

| SIGNALER_CONNEXION                                           |
|--------------------------------------------------------------|
| CONNEXION 0,n ───── 0,1 ALERTE                               |
