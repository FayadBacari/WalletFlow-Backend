namespace WalletFlow.Domain.NotificationsAndSupport;

// Les 9 types d'alerte (code_type_alerte, DD §9.1). L'utilisateur peut désactiver les trois premiers,
// jamais les six alertes de sécurité (GR Notif).
public enum AlertKind
{
    BudgetReached,            // budget_atteint
    NewSuggestion,            // nouvelle_suggestion : une nouvelle stratégie d'économies
    BankAuthorizationToRenew, // autorisation_bancaire
    NewDevice,                // nouvel_appareil
    AccountLocked,            // compte_bloque
    PasswordChange,           // changement_mdp
    EmailChange,              // changement_email
    TwoFactorDeactivation,    // desactivation_double_auth
    BackupCodeUse             // utilisation_code_secours
}
