# Règles de gestion

Source de vérité du projet : les autres documents de conception (modèle de données, stratégie de sécurité) ne contiennent que ce qui découle de ces règles, plus ce qui est nécessaire pour les sécuriser.

Vocabulaire :
- **Paiement** : une opération d'un compte bancaire, sortante (débit, montant négatif) ou entrante (crédit, montant positif).
- **Fournisseur bancaire** : Salt Edge, qui récupère les comptes et les paiements auprès des banques.
- **Marchand** : celui qui reçoit ou envoie l'argent d'un paiement (Netflix, Carrefour, l'employeur…).

## 1. Utilisateurs

- **RG-USR-01** — L'inscription, la connexion, le mot de passe oublié, le changement d'adresse e-mail et la double authentification sont gérés par Keycloak. L'application ne voit et ne stocke jamais de mot de passe.
- **RG-USR-02** — Le mot de passe compte au moins 12 caractères. Après 5 échecs de connexion consécutifs, le compte est bloqué 15 minutes.
- **RG-USR-03** — L'adresse e-mail doit être confirmée avant toute utilisation de l'application.
- **RG-USR-04** — La double authentification (application d'authentification) est proposée et reste facultative.
- **RG-USR-05** — Avant sa première utilisation, l'utilisateur doit accepter les conditions générales d'utilisation et la politique de confidentialité. L'application conserve la version acceptée et sa date. Quand une nouvelle version est publiée, l'utilisateur doit l'accepter à sa prochaine connexion pour continuer.
- **RG-USR-06** — Le profil de l'utilisateur dans l'application est créé à sa première utilisation, rattaché à son compte Keycloak. L'application garde une copie de son adresse e-mail, mise à jour à chaque connexion, pour lui envoyer ses alertes.
- **RG-USR-07** — Il n'existe qu'un seul rôle : utilisateur. Cette version n'a pas d'interface d'administration.
- **RG-USR-08** — Un utilisateur ne voit et ne modifie que ses propres données.

## 2. Connexions bancaires

- **RG-CNX-01** — L'utilisateur connecte une banque depuis l'écran du fournisseur bancaire : il choisit sa banque, s'authentifie auprès d'elle et accepte le partage de ses comptes et de ses paiements. L'application n'enregistre ni les soldes ni l'identité du titulaire.
- **RG-CNX-02** — L'application ne transmet au fournisseur bancaire aucune donnée personnelle de l'utilisateur (ni nom, ni adresse e-mail) : elle l'identifie par un identifiant interne opaque.
- **RG-CNX-03** — Un utilisateur peut avoir au plus 5 connexions bancaires.
- **RG-CNX-04** — Si l'utilisateur abandonne ou échoue pendant la connexion, rien n'est enregistré et il peut recommencer.
- **RG-CNX-05** — Un utilisateur a au plus une connexion par banque. S'il choisit une banque déjà connectée, l'application lui propose de renouveler la connexion existante.
- **RG-CNX-06** — Une connexion a un état : *active*, *consentement expiré* ou *en erreur*.
- **RG-CNX-07** — Le consentement donné à la banque a une durée limitée (en général 180 jours). L'application connaît sa date de fin. À cette date, ou plus tôt si le consentement est révoqué auprès de la banque, la connexion passe en *consentement expiré* : la synchronisation s'arrête, les comptes et les paiements déjà importés sont conservés.
- **RG-CNX-08** — L'utilisateur peut renouveler une connexion (consentement expiré ou en erreur) : il s'authentifie de nouveau auprès de sa banque, ses comptes et ses paiements sont conservés, et les paiements manquants depuis la dernière synchronisation sont importés, dans la limite de ce que la banque fournit.
- **RG-CNX-09** — L'utilisateur peut supprimer une connexion, après confirmation. Le consentement est révoqué auprès du fournisseur bancaire, et les comptes et paiements de cette connexion sont supprimés, ainsi que les abonnements et les alertes qui ne reposaient que sur eux. Ses catégories et ses règles de classement sont conservées.
- **RG-CNX-10** — Chaque connexion apporte un ou plusieurs comptes bancaires. Un compte a un nom, un type (courant, épargne, carte…) et une devise. Un compte multidevise (Revolut, par exemple) apparaît comme un compte par devise.
- **RG-CNX-11** — Un compte que la banque ne fournit plus (compte clôturé) est conservé avec ses paiements et marqué comme *clos*.

## 3. Synchronisation des paiements

- **RG-SYN-01** — À la première connexion d'une banque, l'application importe immédiatement le plus long historique que la banque fournit, sans dépasser 24 mois.
- **RG-SYN-02** — Les nouveaux paiements de chaque connexion active sont récupérés automatiquement une fois par jour.
- **RG-SYN-03** — L'utilisateur peut demander une actualisation d'une connexion. Si la banque ne l'autorise pas encore, l'application lui indique à partir de quand ce sera possible.
- **RG-SYN-04** — Un paiement est enregistré avec : son compte, sa date d'opération, son montant signé, sa devise, son libellé, son marchand quand il est connu, son montant et sa devise d'origine quand il a été converti (paiement à l'étranger, abonnement facturé en dollars), la catégorie proposée par le fournisseur bancaire quand il en fournit une, et son statut : *en attente* ou *comptabilisé*.
- **RG-SYN-05** — Un même paiement n'est jamais importé deux fois.
- **RG-SYN-06** — Un paiement en attente peut changer de montant, devenir comptabilisé ou disparaître (paiement annulé). L'application suit ces changements. Une catégorie choisie par l'utilisateur sur un paiement en attente est conservée quand il devient comptabilisé.
- **RG-SYN-07** — L'utilisateur ne peut ni créer, ni modifier, ni supprimer un paiement : il reflète la banque. Seule sa catégorie se modifie.
- **RG-SYN-08** — Une synchronisation qui échoue est relancée automatiquement. Après 3 jours d'échecs consécutifs, la connexion passe *en erreur*.

## 4. Catégories

- **RG-CAT-01** — L'application fournit des catégories système : Loyer, Courses, Restaurants et sorties, Transports, Santé, Shopping, Loisirs, Abonnements, Factures (énergie, téléphone, internet), Assurances, Impôts et taxes, Épargne, Voyages, Frais bancaires, Retraits d'espèces, Autres dépenses, Revenus, Virements internes et À classer.
- **RG-CAT-02** — Chaque catégorie système a une couleur fixe. Les catégories système ne peuvent être ni renommées, ni modifiées, ni supprimées.
- **RG-CAT-03** — L'utilisateur peut créer ses propres catégories, soit au premier niveau, soit comme sous-catégorie d'une catégorie de premier niveau (système ou à lui). Il n'y a pas plus de deux niveaux. « À classer » ne peut pas avoir de sous-catégorie.
- **RG-CAT-04** — Une catégorie de l'utilisateur a un nom de 1 à 40 caractères et une couleur choisie dans une palette. Deux catégories de même niveau et de même parent ne peuvent pas porter le même nom, sans tenir compte des majuscules et des accents. Une catégorie de premier niveau ne peut pas porter le nom d'une catégorie système.
- **RG-CAT-05** — L'utilisateur peut renommer sa catégorie et changer sa couleur. Il peut aussi la déplacer : une sous-catégorie peut passer sous une autre catégorie de premier niveau ou remonter au premier niveau ; une catégorie de premier niveau peut devenir sous-catégorie si elle n'a pas elle-même de sous-catégorie.
- **RG-CAT-06** — Un utilisateur peut avoir au plus 100 catégories à lui.
- **RG-CAT-07** — Pour supprimer une catégorie, l'utilisateur choisit la catégorie qui reçoit ses paiements et ses règles de classement. Une catégorie qui a des sous-catégories ne peut pas être supprimée.
- **RG-CAT-08** — « Revenus », « Virements internes » et leurs sous-catégories sont exclues du graphique des dépenses.

## 5. Classement des paiements

- **RG-CLA-01** — Chaque paiement a exactement une catégorie, déterminée dans cet ordre :
  1. la catégorie choisie par l'utilisateur pour ce paiement précis ;
  2. sinon, la règle de classement de l'utilisateur pour le marchand de ce paiement ;
  3. sinon, la correspondance par défaut vers une catégorie système, à partir de la catégorie du fournisseur bancaire, ou à défaut du code d'activité du commerçant (code MCC des paiements par carte) ;
  4. sinon, « À classer ».
- **RG-CLA-02** — L'utilisateur peut changer la catégorie de n'importe quel paiement, vers n'importe quelle catégorie.
- **RG-CLA-03** — En changeant la catégorie d'un paiement, l'utilisateur peut choisir « appliquer aux paiements similaires ». Cela crée une règle de classement pour le marchand de ce paiement, ou remplace celle qui existait : tous les paiements passés et futurs de ce marchand prennent cette catégorie, sauf ceux dont l'utilisateur a choisi la catégorie un par un. Le paiement de départ suit alors la règle.
- **RG-CLA-04** — Le marchand d'un paiement est l'identifiant de marchand fourni par le fournisseur bancaire. À défaut, c'est le libellé débarrassé de ce qui change d'un paiement à l'autre (dates, numéros de carte, références). Si aucun marchand ne peut être déterminé, « appliquer aux paiements similaires » n'est pas proposé.
- **RG-CLA-05** — L'utilisateur peut annuler le choix fait sur un paiement : il reprend alors la catégorie donnée par sa règle ou par défaut.
- **RG-CLA-06** — L'utilisateur peut consulter et supprimer ses règles de classement. Quand une règle est supprimée, les paiements qu'elle classait reprennent leur catégorie par défaut, sauf ceux dont l'utilisateur a choisi la catégorie un par un.
- **RG-CLA-07** — Un utilisateur peut avoir au plus 500 règles de classement.

## 6. Graphique des dépenses

- **RG-STA-01** — Le graphique montre, pour une période, le total dépensé par catégorie de premier niveau, la part de chaque catégorie et le nombre de paiements. L'utilisateur peut ouvrir une catégorie pour voir ses sous-catégories et ses paiements.
- **RG-STA-02** — La période est par défaut le mois en cours. L'utilisateur peut choisir un autre mois ou une période libre de 24 mois au plus. Un paiement appartient à la période qui contient sa date d'opération.
- **RG-STA-03** — Le total dépensé d'une catégorie est la somme de ses débits, moins ses crédits (remboursements). Pour « À classer », seuls les débits comptent : un crédit pas encore classé (un salaire, par exemple) ne doit pas masquer les dépenses à classer. Une catégorie dont le total est nul ou négatif n'apparaît pas dans la répartition mais reste visible dans le détail.
- **RG-STA-04** — Les paiements en attente sont comptés et signalés comme tels.
- **RG-STA-05** — Les totaux sont calculés par devise du compte, sans conversion. L'utilisateur choisit la devise affichée parmi celles de ses comptes, en euros par défaut.
- **RG-STA-06** — L'utilisateur peut limiter le graphique à certains de ses comptes.
- **RG-STA-07** — L'utilisateur peut voir l'évolution mois par mois, sur les 12 derniers mois, du total d'une catégorie.

## 7. Abonnements

- **RG-ABO-01** — L'application détecte les paiements récurrents (abonnements) à partir des débits comptabilisés de tous les comptes de l'utilisateur.
- **RG-ABO-02** — Les paiements sont regroupés par marchand et par devise. La devise d'origine est utilisée quand elle existe, pour qu'un abonnement facturé en dollars ne paraisse pas changer de prix avec le taux de change. Un même marchand peut porter plusieurs abonnements (plusieurs abonnements Apple, par exemple) : ils sont séparés par montant proche (écart de 20 % au plus).
- **RG-ABO-03** — Un groupe devient un abonnement quand ses paiements se suivent à intervalle régulier et que ses montants restent proches (écart de 20 % au plus par rapport à la médiane du groupe) :

  | Périodicité | Intervalle entre deux paiements | Paiements nécessaires |
  |---|---|---|
  | Hebdomadaire | 6 à 8 jours | 3 |
  | Mensuelle | 27 à 34 jours | 3 |
  | Trimestrielle | 85 à 97 jours | 2 |
  | Annuelle | 358 à 372 jours | 2 |

  Entre le premier et le dernier paiement de la suite, au plus un autre paiement du groupe est toléré (un doublon, par exemple).

- **RG-ABO-04** — Un abonnement a : un marchand, un nom (celui du marchand, modifiable par l'utilisateur), une périodicité, une devise, son montant actuel, la date de son dernier paiement, la date prévue du prochain (dernier paiement plus la périodicité) et l'historique de ses montants (date et montant de chaque changement).
- **RG-ABO-05** — Un abonnement détecté est *à confirmer*. L'utilisateur peut le *confirmer* ou l'*ignorer*. Un abonnement ignoré n'est plus proposé ni surveillé. L'utilisateur peut revenir sur ce choix.
- **RG-ABO-06** — Une fois l'abonnement détecté, un nouveau débit du même marchand et de la même devise lui est rattaché :
  - quand sa date tombe dans l'intervalle attendu, quel que soit son montant (c'est ainsi qu'une hausse de prix est vue) ;
  - ou, hors de cet intervalle, quand son montant est proche du montant actuel (écart de 20 % au plus) : c'est ainsi qu'un prélèvement en double est vu.

  Un débit qui ne remplit aucune des deux conditions n'est pas rattaché (achat ponctuel chez le même marchand). Si le marchand porte plusieurs abonnements, le débit va à celui dont le montant est le plus proche.
- **RG-ABO-07** — Un abonnement sans paiement depuis plus de deux périodes est *terminé*. Il redevient *actif* si un nouveau paiement lui est rattaché. Un abonnement terminé ne déclenche pas d'alerte.

## 8. Alertes

- **RG-ALE-01** — **Prélèvement en double** : deux débits rattachés au même abonnement à moins de la moitié de sa périodicité l'un de l'autre (moins de 15 jours pour un abonnement mensuel, par exemple).
- **RG-ALE-02** — **Hausse de prix** : un débit supérieur au précédent du même abonnement d'au moins 3 % et d'au moins 0,50 dans sa devise. L'alerte donne l'ancien et le nouveau montant. Une baisse ne déclenche pas d'alerte mais entre dans l'historique des montants.
- **RG-ALE-03** — Les alertes d'abonnement ne concernent que les abonnements à confirmer ou confirmés, et que les débits datés de moins de 30 jours importés après la fin du premier import : l'historique importé à la connexion d'une banque ne déclenche pas d'alerte.
- **RG-ALE-04** — L'utilisateur peut désactiver les alertes de hausse de prix d'un abonnement (facture de téléphone qui varie chaque mois, par exemple).
- **RG-ALE-05** — **Consentement bientôt expiré** : 7 jours avant la fin du consentement d'une connexion. **Consentement expiré** : le jour où il expire. **Connexion en erreur** : quand une connexion passe en erreur.
- **RG-ALE-06** — Un même événement ne produit qu'une seule alerte.
- **RG-ALE-07** — Une alerte a un type, une date, l'abonnement ou la connexion concerné, ses détails et un état *lue* ou *non lue*. L'utilisateur peut la marquer comme lue ou la supprimer. Les alertes de plus de 12 mois sont supprimées.
- **RG-ALE-08** — Les alertes s'affichent toujours dans l'application. Elles sont aussi envoyées par e-mail, sauf si l'utilisateur a désactivé l'envoi par e-mail. L'envoi par e-mail est activé par défaut.

## 9. Données personnelles

- **RG-RGPD-01** — L'utilisateur peut télécharger toutes ses données dans un fichier : profil, connexions, comptes, paiements, catégories, règles de classement, abonnements et alertes.
- **RG-RGPD-02** — L'utilisateur peut supprimer son compte. Il doit s'être authentifié depuis moins de 5 minutes et confirmer. La suppression est définitive : compte Keycloak, client chez le fournisseur bancaire et toutes ses données dans l'application. Elle reprend automatiquement si une partie échoue, jusqu'à ce que tout soit supprimé.
- **RG-RGPD-03** — Les données supprimées disparaissent des sauvegardes au plus tard 30 jours après.
- **RG-RGPD-04** — Le compte d'un utilisateur qui ne s'est pas connecté à l'application pendant 24 mois est supprimé. L'utilisateur est prévenu par e-mail 30 jours avant.
