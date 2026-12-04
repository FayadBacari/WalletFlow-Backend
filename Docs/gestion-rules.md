# Les règles de gestion


## Cadre général

- Rôles :
  - **Visiteur** : personne non connectée.
  - **Utilisateur** : personne inscrite et connectée.
  - **Administrateur** : gère le support et les comptes bloqués.
- Les comptes sont gérés par le service d'identité de WalletFlow : inscription, connexion, mot de passe, double authentification et passkeys. Le reste de l'application ne voit et ne garde aucun mot de passe.


## Interface et Authentification

- Le visiteur peut se rendre sur la page d'accueil de l'application.
- Le visiteur peut s'inscrire avec son adresse e-mail. Il choisit son mot de passe en ouvrant le lien de confirmation.
- Le visiteur peut se connecter avec son adresse e-mail et son mot de passe, ou avec une passkey si son appareil le permet.
- Le visiteur peut demander à retrouver son mot de passe s'il le perd.
- L'utilisateur peut se déconnecter.
- À sa première connexion, l'utilisateur accepte les conditions d'utilisation et déclare être majeur. Son espace WalletFlow n'est créé qu'après.
- Le compte n'est actif qu'après confirmation de l'adresse e-mail, par un lien envoyé à l'inscription.
- Si l'e-mail de confirmation ne peut pas partir, l'application invite à le redemander plus tard avec « Mot de passe oublié ».
- Tant que l'adresse n'est pas confirmée, le lien peut être renvoyé, au plus une fois toutes les 30 secondes, ou redemandé avec « Mot de passe oublié ».
- Un compte non confirmé est effacé 25 heures après l'inscription, une heure après la fin de validité de son lien de confirmation.
- Une inscription dont l'adresse est confirmée, mais dont le mot de passe n'a jamais été choisi, est effacée 7 jours après l'inscription.
- Le mot de passe contient de 12 à 128 caractères, dont une majuscule, une minuscule, un chiffre et un caractère spécial.
- L'utilisateur peut ajouter une passkey à son compte, et la retirer.
- L'utilisateur peut activer la double authentification avec une application d'authentification. Il reçoit alors 12 codes de secours.
- Pour activer ou désactiver la double authentification, ou pour gérer ses passkeys, l'utilisateur confirme d'abord son identité. La double authentification n'est active qu'après un premier code de son application.
- Désactiver la double authentification retire l'application d'authentification et les codes de secours.
- En réactivant la double authentification, l'utilisateur reçoit 12 nouveaux codes de secours.
- Si la double authentification est activée, la connexion par mot de passe demande aussi un code de l'application ou un code de secours. Une connexion par passkey n'en demande pas.
- L'utilisateur dispose de 5 tentatives de connexion avant que son compte soit bloqué. Un mauvais code de double authentification compte aussi comme une tentative.
- Le blocage est temporaire : 15 minutes la première fois, puis 15 minutes de plus à chaque nouveau blocage, sans dépasser 24 heures. Pendant le blocage, même le bon mot de passe et le bon code ne permettent pas d'entrer. Une passkey permet encore d'entrer pendant le blocage : elle ne se devine pas.
- Le compteur de tentatives repart à zéro après une connexion réussie par mot de passe, ou après un an sans nouvel échec. Une connexion par passkey ne le change pas.
- L'utilisateur est prévenu par e-mail quand son compte est bloqué. Pour le débloquer avant la fin du blocage, il contacte le support.
- La récupération du mot de passe se fait par un lien à usage unique, valable 30 minutes. Le mot de passe n'est jamais envoyé par e-mail.
- Après une récupération, l'utilisateur se connecte avec son nouveau mot de passe.
- Une récupération du mot de passe ne désactive pas la double authentification.
- Si l'utilisateur a perdu son téléphone et ses codes de secours, le support peut envoyer à l'adresse de son compte un lien qui désactive la double authentification. Le lien demande le mot de passe, et ne marche que si celui-ci n'a pas changé depuis au moins 7 jours. Toutes les sessions du compte se ferment alors.
- Après 5 mauvais mots de passe, ce lien est annulé : il faut en redemander un au support.
- En cas d'échec de connexion, le message est le même, que l'adresse e-mail existe ou non (« Identifiants incorrects »), pour ne pas révéler quels comptes existent.
- La page « mot de passe oublié » affiche le même message, que l'adresse existe ou non. L'inscription, elle, indique qu'une adresse est déjà utilisée.
- La session se ferme automatiquement après 30 minutes d'inactivité, et au plus tard 12 heures après la connexion.


## Comptes Bancaires

- L'utilisateur peut consulter tous ses comptes bancaires.
- L'utilisateur connecte sa banque à WalletFlow par l'intermédiaire d'un prestataire agréé. La connexion est en lecture seule : WalletFlow ne peut faire ni virement ni paiement.
- L'identification se fait sur la page de la banque : WalletFlow ne voit jamais les identifiants bancaires.
- Les comptes, les soldes et les transactions viennent de la banque. Dans WalletFlow, l'utilisateur peut seulement changer la catégorie d'une transaction ou la marquer comme transfert.
- Seuls les comptes en euros sont ajoutés à WalletFlow.
- Seules les transactions comptabilisées par la banque sont ajoutées : une transaction en attente apparaît une fois comptabilisée.
- À la connexion d'une banque, l'application récupère jusqu'à un an de transactions.
- La date d'une transaction est sa date comptable, celle du relevé.
- Le solde affiché est le solde comptable donné par la banque, ou le plus proche si elle ne le donne pas.
- Le solde est mis à jour à chaque ouverture de l'application, et jusqu'à 4 fois par jour en arrière-plan. L'application affiche la date et l'heure de la dernière mise à jour.
- Si la banque ne répond pas, l'application affiche le dernier solde connu, avec sa date.
- L'autorisation donnée à la banque est à renouveler au plus tard tous les 180 jours, plus tôt si la banque n'accepte pas une durée aussi longue. L'application prévient l'utilisateur 7 jours avant.
- L'utilisateur peut déconnecter une banque : les comptes et les transactions de cette banque sont supprimés de WalletFlow, et l'autorisation est révoquée. L'application prévient l'utilisateur et lui demande de confirmer.
- Les transferts entre deux comptes de l'utilisateur ne sont comptés ni comme des dépenses, ni comme des revenus.
- L'utilisateur peut marquer une transaction comme transfert entre deux de ses comptes.
- L'utilisateur peut retirer la marque de transfert. Marquer une transaction ne marque pas celle de l'autre compte.
- L'utilisateur peut consulter son solde total, tous comptes confondus.
- Le solde total additionne le dernier solde connu de chaque compte, même si sa banque ne répond pas, avec la date du plus ancien.
- L'utilisateur peut rechercher une transaction par libellé, montant ou date.
- La recherche par montant ne tient pas compte du signe : 12,50 € trouve une dépense comme un revenu.


## Stratégies d'économies

- L'utilisateur peut voir des stratégies d'économies adaptées à ses dépenses.
- Les stratégies reposent sur des règles fixes. Chaque stratégie indique pourquoi elle apparaît et combien elle permet d'économiser par mois.
- Une stratégie apparaît quand une catégorie dépasse de plus de 20 % sa moyenne des 3 derniers mois.
- Une stratégie apparaît quand l'épargne du mois (revenus moins dépenses) est inférieure à 20 % des revenus.
- Les stratégies basées sur des moyennes n'apparaissent qu'à partir de 3 mois d'historique.
- L'utilisateur peut accepter une stratégie. Pour un dépassement de catégorie, l'application lui propose alors de fixer le budget mensuel de la catégorie à sa moyenne des 3 derniers mois.
- L'utilisateur peut ignorer une stratégie. Une stratégie ignorée ne réapparaît pas. Pendant 30 jours, aucune stratégie de la même règle, ni de la même catégorie, n'est proposée.
- L'utilisateur voit combien il a économisé grâce aux stratégies acceptées, pendant les 3 mois qui suivent le mois évalué :
  - pour un dépassement, ce que la catégorie a dépensé en moins que pendant le mois évalué ;
  - pour l'épargne du mois, ce que l'utilisateur a épargné en plus que pendant le mois évalué.
  Chaque mois compte au plus le montant de la stratégie, et jamais moins de zéro.
- Les stratégies portent sur le dernier mois complet, heure de Paris. Elles sont calculées une seule fois, à partir du 5 du mois suivant, pour laisser à la banque le temps de transmettre les dernières opérations.
- Une opération que la banque transmet après ce calcul ne change plus les stratégies de son mois.
- Le montant à économiser par mois est, selon la règle : ce que la catégorie a dépensé au-dessus de sa moyenne, ou ce qui manque à l'épargne du mois pour atteindre 20 % des revenus.
- Le dépassement ne concerne qu'une catégorie de dépenses. La règle sur l'épargne du mois ne s'applique qu'à un mois qui a des revenus et dont tout l'historique est connu.
- Une stratégie acceptée ou ignorée ne change plus.
- Une stratégie restée sans réponse est remplacée par celles du mois suivant.
- Supprimer une catégorie retire ses stratégies sans réponse. Les économies déjà réalisées restent comptées.
- Une seule alerte « nouvelle stratégie » est envoyée par mois, quand le calcul du mois en propose au moins une.
- L'application ne recommande aucun produit financier (livret, placement, crédit, assurance) ni aucun fournisseur.


## Dépenses et graphiques

- L'utilisateur peut voir la répartition de ses dépenses par catégorie (graphique en anneau ou en camembert).
- L'utilisateur peut voir l'évolution de ses dépenses et de ses revenus mois par mois (graphique en barres ou en courbe).
- Dans les graphiques, chaque catégorie compte pour son total net : un remboursement réduit ses dépenses. Une catégorie dont le total est négatif compte comme une dépense, positif comme un revenu.
- L'utilisateur peut comparer le mois en cours avec la moyenne des 3 derniers mois, catégorie par catégorie.
- La moyenne des 3 derniers mois porte sur les 3 mois complets avant le mois en cours. Elle n'apparaît qu'avec 3 mois complets d'historique.
- Le mois en cours est comparé tel qu'il est, au jour où l'utilisateur le regarde.
- Le mois en cours commence à minuit, heure de Paris.
- L'utilisateur peut filtrer les graphiques par période (mois, trimestre, année, dates choisies) et par compte.
- Le filtre par compte montre tous les comptes ou un seul.
- L'utilisateur peut créer, renommer et supprimer ses propres catégories.
- Deux catégories d'un même utilisateur ne peuvent pas porter le même nom, sans tenir compte des majuscules.
- L'utilisateur peut changer la catégorie d'une transaction.
- À son arrivée depuis la banque, chaque transaction reçoit automatiquement une catégorie d'après son libellé, grâce à des règles communes fournies par l'application (par exemple « CARREFOUR » → Alimentation). Si aucune catégorie ne correspond, elle est classée dans « Autres ».
- Une règle commune reconnaît un mot entier du libellé, sans tenir compte des majuscules ni des accents. Si plusieurs règles le reconnaissent, la plus longue l'emporte.
- Quand l'utilisateur change la catégorie d'une transaction, l'application lui propose d'appliquer ce choix aux prochaines transactions qui ont le même libellé.
- Deux libellés sont les mêmes s'ils ne diffèrent que par les chiffres, la ponctuation, les majuscules, les accents ou les espaces : « CB CARREFOUR 12/11 » et « CB CARREFOUR 03/12 » ont le même libellé.
- Un nouveau choix pour le même libellé remplace la règle précédente de l'utilisateur.
- Une règle créée par l'utilisateur l'emporte sur une règle commune.
- L'utilisateur peut fixer un budget mensuel par catégorie.
- Chaque transaction appartient à une seule catégorie.
- Catégories par défaut : Logement, Alimentation, Transport, Loisirs, Santé, Shopping, Revenus, Autres.
- Supprimer une catégorie déplace ses transactions dans « Autres ».
- Les catégories par défaut se renomment et se suppriment comme les autres, sauf « Autres », qui ne peut être ni renommée ni supprimée.
- L'utilisateur est alerté quand il atteint 80 %, puis 100 % du budget d'une catégorie. Chaque seuil ne déclenche qu'une alerte par catégorie et par mois.
- Seules les dépenses du mois en cours déclenchent une alerte de budget : une opération d'un mois passé n'en déclenche aucune.
- Si une opération fait passer les deux seuils d'un coup, seule l'alerte de 100 % est envoyée.


## Compte et données personnelles

- L'utilisateur peut changer son mot de passe.
- L'utilisateur peut changer son adresse e-mail.
- L'utilisateur peut changer ses données personnelles : son nom et son prénom.
- L'utilisateur peut effacer son nom et son prénom.
- L'utilisateur peut télécharger toutes ses données dans un fichier (droit à la portabilité prévu par le RGPD).
- Le fichier contient toutes les données que l'utilisateur voit dans l'application, sans les montants calculés à partir d'elles, et sans aucun mot de passe, code ni secret de connexion, ni le journal de sécurité.
- Changer le mot de passe ou l'adresse e-mail, ou télécharger ses données, demande de confirmer son identité : le mot de passe, et un code de l'application ou un code de secours si la double authentification est activée, ou une passkey.
- La nouvelle adresse e-mail doit être confirmée par un lien. L'ancienne adresse reçoit un message qui prévient du changement.
- Pour confirmer sa nouvelle adresse, l'utilisateur ouvre le lien reçu : son identité a déjà été confirmée au moment de la demande. Tant qu'elle n'est pas confirmée, l'ancienne reste valable. Un nouveau lien remplace l'ancien.
- Si la nouvelle adresse est déjà utilisée par un autre compte, la demande est refusée et l'application le dit, comme à l'inscription.
- L'ancienne adresse est prévenue une fois le changement confirmé.
- Après un changement ou une récupération de mot de passe, les autres appareils connectés sont déconnectés.


## Administrateur et administration

- L'administrateur peut répondre aux demandes de support.
- Seul l'administrateur répond à une demande. Pour ajouter quelque chose, l'utilisateur écrit une nouvelle demande.
- Chaque réponse part par e-mail, avec son texte, à l'adresse du compte ou à l'adresse de contact du visiteur.
- L'administrateur peut débloquer un compte.
- L'administrateur peut envoyer à un compte le lien qui désactive sa double authentification. Il ne voit ni ce lien ni le mot de passe. Il ne peut pas l'envoyer à un compte sans double authentification, ni à un compte dont le mot de passe a changé il y a moins de 7 jours.
- L'administrateur retrouve un compte par son adresse exacte, avec son état. Il ne peut pas parcourir la liste des utilisateurs.
- L'administrateur doit avoir activé la double authentification pour utiliser l'administration.
- L'administrateur ne voit ni les comptes bancaires, ni les transactions, ni les soldes des utilisateurs. Chacune de ses actions qui change quelque chose, et chacune de ses recherches de compte, est enregistrée dans le journal de sécurité.
- L'administrateur peut voir des statistiques globales et anonymes : les comptes par état, les blocages des 30 derniers jours, les connexions bancaires actives et les demandes de support par état. Aucun chiffre ne porte sur l'argent.
- Le rôle d'administrateur est attribué ou retiré uniquement par le responsable du projet, depuis le serveur.
- Les connexions et les actions sensibles sont enregistrées dans un journal de sécurité.
- L'utilisateur peut contacter le support en cas de problème.
- L'utilisateur peut suivre l'état de ses demandes (envoyée, en cours, résolue).
- Une demande passe « en cours » à chaque réponse, même si elle était « résolue ». L'administrateur la marque « résolue », avec ou sans réponse.
- Une demande de support est effacée un an après son envoi, avec ses réponses.
- Un visiteur non connecté peut aussi contacter le support, par exemple si son compte est bloqué.


## Notifications

- L'utilisateur peut choisir comment il reçoit ses alertes : par e-mail, par notification sur son téléphone, ou les deux.
- L'utilisateur peut activer ou désactiver chaque type d'alerte.
- Types d'alertes : budget d'une catégorie atteint, nouvelle stratégie d'économies, autorisation bancaire à renouveler, et les alertes de sécurité : connexion depuis un nouvel appareil, compte bloqué, changement de mot de passe ou d'adresse e-mail, désactivation de la double authentification, utilisation d'un code de secours.
- Les alertes de sécurité (connexion depuis un nouvel appareil, compte bloqué, changement de mot de passe ou d'adresse e-mail, désactivation de la double authentification, utilisation d'un code de secours) ne peuvent pas être désactivées.
- Tant que l'application mobile n'existe pas, toutes les alertes partent par e-mail. Le choix du téléphone est gardé pour plus tard.
- Les alertes restent générales : elles ne contiennent aucun montant.
- La toute première connexion d'un compte ne déclenche pas l'alerte de nouvel appareil.


## Suppression

- L'utilisateur peut supprimer son compte.
- La suppression demande de confirmer son identité : le mot de passe, et un code si la double authentification est activée, ou une passkey, puis de confirmer.
- La demande de suppression révoque aussi l'autorisation donnée à la banque. Les comptes et les transactions restent jusqu'à l'effacement, sans mise à jour.
- Après la demande, l'utilisateur a 30 jours pour changer d'avis : se reconnecter annule la suppression. Il retrouve alors toutes ses données, et n'a qu'à renouveler l'autorisation de sa banque. Passé ce délai, toutes ses données sont effacées définitivement, y compris des sauvegardes au plus tard 30 jours après. Dans le journal de sécurité, ses événements perdent son identifiant et son adresse IP.
- Le service d'identité garde l'historique des connexions, adresse e-mail et adresse IP comprises, un an après chaque connexion, même après l'effacement du compte : il sert à la sécurité.
- Un e-mail confirme la demande de suppression, un autre son annulation, et un dernier l'effacement définitif.
