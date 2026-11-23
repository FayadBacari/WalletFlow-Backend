namespace WalletFlow.Api.Contracts;

// Les phrases de refus que l'API montre au visiteur. Les cas d'utilisation disent seulement ce qui s'est passé :
// c'est ici, à la frontière HTTP, que chaque résultat reçoit sa phrase.
public static class ErrorMessages
{
    // Le même message quelle que soit la raison du refus : il ne dit jamais si le compte existe (GR Auth).
    public const string WrongCredentials = "Identifiants incorrects";

    // Le serveur refuse un calcul coûteux qu'il ne peut pas faire tout de suite : la requête n'a rien changé, et peut être refaite.
    public const string ServerBusy = "Le serveur est très demandé. Réessaie dans quelques secondes.";

    public const string EmailNotConfirmed =
        "Ton adresse e-mail n'est pas encore confirmée. Ouvre le lien reçu par e-mail, ou inscris-toi à nouveau pour en recevoir un autre.";

    public const string InvalidEmailAddress = "L'adresse e-mail n'est pas valide.";

    // Les deux cases des CGU, obligatoires pour s'inscrire (CGU).
    public const string TermsNotAccepted = "Accepte les conditions générales d'utilisation pour créer ton compte.";
    public const string AdultNotConfirmed = "WalletFlow est réservé aux personnes d'au moins 18 ans : confirme-le pour créer ton compte.";

    public const string PasswordBreaksRules =
        "Le mot de passe doit contenir de 12 à 128 caractères, dont une majuscule, une minuscule, un chiffre et un caractère spécial, sans caractère invisible.";

    // Un mot de passe des fuites connues : les attaquants l'essaient en premier, sur tous les sites (SS §2).
    public const string BreachedPassword =
        "Ce mot de passe apparaît dans une fuite de données connue : il serait parmi les premiers essayés. Choisis-en un autre.";

    public const string ConfirmationLinkNoLongerValid = "Ce lien n'est plus valable. Inscris-toi à nouveau pour en recevoir un autre.";

    public const string WrongConfirmationPassword = "Ce n'est pas le mot de passe choisi à l'inscription. Si tu l'as oublié, inscris-toi à nouveau.";

    public const string UnlockLinkNoLongerValid = "Ce lien n'est plus valable. Si ton compte est encore bloqué, utilise « Mot de passe oublié ».";

    public const string RecoveryLinkNoLongerValid = "Ce lien n'est plus valable. Demande un nouveau lien avec « Mot de passe oublié ».";

    // Le mot de passe actuel, redemandé avant une action sensible (SS §2), ou à la confirmation d'une nouvelle adresse.
    public const string WrongCurrentPassword = "Ce mot de passe n'est pas le bon.";

    public const string TwoFactorAlreadyEnabled = "La double authentification est déjà activée.";

    public const string ActivationMustRestart = "Cette activation n'est plus valable. Recommence depuis le début.";

    public const string WrongTwoFactorCode = "Ce code n'est pas bon. Vérifie-le, ou attends le code suivant.";

    // Le même message pour un mauvais mot de passe et pour un mauvais code : une session volée ne peut pas servir à tester des mots de passe un par un.
    public const string WrongPasswordOrCode = "Le mot de passe ou le code n'est pas bon.";

    public const string TwoFactorNotEnabled = "La double authentification n'est pas activée.";

    public const string LoginMustRestart = "Cette connexion n'est plus valable. Reconnecte-toi.";

    public const string PersonalNameBreaksRules =
        "Ce champ contient de 1 à 50 caractères, sans caractère invisible. Laisse-le vide pour l'effacer.";

    public const string AccountChangedMeanwhile = "Ton compte vient de changer. Réessaie.";

    public const string SameEmailAddress = "C'est déjà l'adresse de ton compte.";

    public const string EmailChangeLinkNoLongerValid =
        "Ce lien n'est plus valable. Demande un nouveau changement d'adresse depuis ton compte.";

    // Seul le propriétaire de la boîte mail, qui a aussi le mot de passe du compte, peut lire ce message (voir EmailChangeConfirmationService).
    public const string EmailAlreadyUsed = "Cette adresse est déjà utilisée par un autre compte.";

    public const string CategoryNameBreaksRules = "Le nom d'une catégorie contient de 1 à 50 caractères, sans caractère invisible.";

    public const string CategoryNameAlreadyUsed = "Tu as déjà une catégorie qui porte ce nom.";

    // Le nombre écrit ici est CategoryRules.MaximumCountPerUser : un test vérifie qu'ils restent égaux.
    public const string TooManyCategories = "Tu as déjà 100 catégories, le maximum. Supprimes-en une pour en créer une autre.";

    public const string OtherCategoryIsFixed = "La catégorie « Autres » ne peut être ni renommée ni supprimée.";

    // Les montants écrits ici sont ceux de CategoryRules, en euros : 1 centime et 1 000 000 000 centimes.
    public const string CategoryBudgetBreaksRules = "Le budget mensuel va de 0,01 € à 10 000 000 €.";

    public const string CategoriesChangedMeanwhile = "Tes catégories viennent de changer. Réessaie.";

    public const string BankNotOffered = "Cette banque n'est pas proposée.";

    public const string BankServiceUnavailable = "Le service de connexion bancaire ne répond pas. Réessaie plus tard.";

    // Le même message pour un lien inconnu, expiré, déjà utilisé, ou commencé par un autre compte (SS §7).
    public const string BankLinkNoLongerValid = "Cette connexion bancaire n'est plus valable. Recommence depuis WalletFlow.";

    public const string BankRefusedAuthorization = "La banque n'a pas donné son autorisation. Recommence depuis WalletFlow.";

    public const string NoBankAccountAdded =
        "Aucun compte n'a pu être ajouté : WalletFlow garde seulement les comptes en euros, et chacun une seule fois.";

    public const string BankConnectionsChangedMeanwhile = "Tes connexions bancaires viennent de changer. Réessaie.";

    // Le nombre écrit ici est TransactionRules.MaximumLabelLength : un test vérifie qu'ils restent égaux.
    public const string TransactionSearchTextTooLong = "Le texte cherché contient au plus 255 caractères.";

    // Les montants écrits ici sont ceux de TransactionRules, en euros : 1 centime et 1 000 000 000 centimes.
    public const string TransactionSearchAmountBreaksRules = "Le montant cherché va de 0,01 € à 10 000 000 €.";

    // Le même message pour la recherche des opérations et pour la période d'un graphique.
    public const string DatesReversed = "La date de fin ne peut pas être avant la date de début.";

    // Le nombre écrit ici est TransactionSearchService.MaximumPage : un test vérifie qu'ils restent égaux.
    public const string TransactionSearchPageBreaksRules = "Le numéro de page va de 1 à 200.";

    public const string TransactionLabelWithoutLetter = "Ce libellé ne contient aucune lettre : aucune règle ne peut le reconnaître.";

    public const string TransactionsChangedMeanwhile = "Tes opérations viennent de changer. Réessaie.";

    public const string ChartPeriodRequired = "Choisis une date de début et une date de fin.";

    // La durée écrite ici est ChartRules.MaximumPeriodMonths, en années : un test vérifie qu'elles restent égales.
    public const string ChartPeriodTooLong = "Une période couvre au plus 10 ans.";

    public const string BagNameBreaksRules = "Le nom d'un sac contient de 1 à 50 caractères, sans caractère invisible.";

    // Le nombre écrit ici est BagRules.MaximumCountPerUser : un test vérifie qu'ils restent égaux.
    public const string TooManyBags = "Tu as déjà 100 sacs, le maximum. Supprimes-en un pour en créer un autre.";

    // Les montants écrits ici sont ceux de BagRules, en euros : 1 centime et 1 000 000 000 centimes.
    public const string BagGoalAmountBreaksRules = "Le montant à atteindre va de 0,01 € à 10 000 000 €.";

    public const string BagGoalDateWithoutAmount = "Une date d'objectif va avec un montant à atteindre.";

    public const string BagGoalDateTooEarly = "La date de l'objectif doit être après aujourd'hui.";

    public const string MovementWithoutBag = "Choisis au moins un sac.";

    public const string MovementWithSameBag = "Choisis deux sacs différents.";

    // Les montants écrits ici sont ceux de BagRules, en euros : 1 centime et 1 000 000 000 centimes.
    public const string MovementAmountBreaksRules = "Le montant déplacé va de 0,01 € à 10 000 000 €.";

    public const string SourceBagTooLow = "Ce sac ne contient pas assez d'argent.";

    public const string AvailableMoneyTooLow = "Ton argent disponible ne suffit pas.";

    // Le nombre écrit ici est BagHistoryService.MaximumPage : un test vérifie qu'ils restent égaux.
    public const string BagHistoryPageBreaksRules = "Le numéro de page va de 1 à 200.";

    public const string BagsChangedMeanwhile = "Tes sacs viennent de changer. Réessaie.";

    public const string SuggestionAmountBreaksRules = "Le montant placé va de 0,01 € au montant de la suggestion.";

    public const string SuggestionAlreadyAnswered = "Tu as déjà répondu à cette suggestion.";

    // Le canal des alertes ne fait pas partie de la liste.
    public const string AlertChannelUnknown = "Le canal vaut « email », « phone » ou « emailAndPhone ».";

    // GR Notif : les alertes de sécurité ne peuvent pas être désactivées.
    public const string SecurityAlertCannotBeDisabled = "Les alertes de sécurité ne peuvent pas être désactivées.";

    // SS §5 : le message au support, comme la règle du dictionnaire de données (DD §10.1).
    public const string SupportMessageBreaksRules =
        "Le message contient de 1 à 5 000 caractères, sans caractère invisible autre que le retour à la ligne.";

    public const string SupportRequestNotSaved = "La demande n'a pas pu être enregistrée. Réessaie.";

    // SS §5 : la réponse de l'administrateur suit la règle du message (DD §10.2).
    public const string SupportAnswerBreaksRules =
        "La réponse contient de 1 à 5 000 caractères, sans caractère invisible autre que le retour à la ligne.";

    public const string SupportRequestStatusUnknown = "L'état vaut « sent », « inProgress » ou « resolved ».";

    public const string SupportRequestAlreadyResolved = "Cette demande est déjà résolue.";

    public const string SupportRequestChangedMeanwhile = "Cette demande vient de changer. Réessaie.";

    // SS §8 : l'administration est réservée à l'administrateur, qui doit avoir activé la double authentification.
    public const string AdministratorOnly = "Cette page est réservée à l'administrateur.";

    public const string AdministratorTwoFactorRequired = "Active la double authentification pour utiliser l'administration.";

    public const string AccountNotLocked = "Ce compte n'est pas bloqué.";

    public const string AccountTwoFactorNotEnabled = "La double authentification de ce compte n'est pas activée.";

    // SS §2 : le lien ne marcherait pas, et c'est le signe d'un voleur de la boîte mail qui vient de réinitialiser le mot de passe.
    public const string AccountPasswordChangedRecently =
        "Le mot de passe de ce compte a changé il y a moins de 7 jours : le lien ne marcherait pas.";

    // Le lien du support qui désactive la double authentification (GR Auth, SS §2).
    public const string TwoFactorLinkNoLongerValid = "Ce lien n'est plus valable. Écris au support pour en recevoir un autre.";

    public const string TwoFactorLinkCancelled =
        "Ce lien est annulé après 5 mauvais mots de passe. Écris au support pour en recevoir un autre.";

    public const string TwoFactorLinkAfterPasswordChange =
        "Ce lien ne marche pas : ton mot de passe a changé il y a moins de 7 jours. Écris au support.";
}
