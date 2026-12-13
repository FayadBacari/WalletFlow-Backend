namespace WalletFlow.Ledger.Domain;

// Correspondance par défaut vers une catégorie système (RG-CLA-01, point 3) : d'abord la catégorie du
// fournisseur bancaire, à défaut le code d'activité du commerçant (MCC). Null si rien ne correspond.
public static class CorrespondanceDefaut
{
    // Catégories du fournisseur bancaire (catégorisation « personal » de Salt Edge, catégories et sous-catégories).
    private static readonly Dictionary<string, string> ParCategorie = Construire(
        (CodesSysteme.Courses, ["groceries", "food_and_groceries", "supermarkets"]),
        (CodesSysteme.RestaurantsSorties, ["food_and_dining", "cafes_and_restaurants", "restaurants", "alcohol_and_bars", "fast_food", "coffee_shops", "bars"]),
        (CodesSysteme.Transports, ["auto_and_transport", "gas_and_fuel", "parking", "public_transportation", "taxi", "service_and_auto_parts", "auto_payment", "tolls", "car_rental", "transport"]),
        (CodesSysteme.Loyer, ["mortgage_and_rent", "rent", "mortgage"]),
        (CodesSysteme.Sante, ["health_and_fitness", "doctor", "pharmacy", "dentist", "health", "medical", "hospital"]),
        (CodesSysteme.Shopping, ["shopping", "clothing", "electronics_and_software", "sporting_goods", "home_supplies", "home_improvement", "books_and_supplies", "gifts", "toys", "baby_supplies", "pet_food_and_supplies", "personal_care", "kids", "pets", "home"]),
        (CodesSysteme.Loisirs, ["entertainment", "amusement", "arts", "games", "movies_and_music", "sports", "hobbies", "kids_activities"]),
        (CodesSysteme.Abonnements, ["newspapers_and_magazines", "subscriptions", "streaming"]),
        (CodesSysteme.Factures, ["bills_and_utilities", "internet", "phone", "mobile_phone", "television", "utilities", "electricity", "water", "gas"]),
        (CodesSysteme.Assurances, ["insurance", "auto_insurance", "car_insurance", "health_insurance", "life_insurance", "property_insurance", "home_insurance"]),
        (CodesSysteme.ImpotsTaxes, ["taxes", "tax", "property_tax", "income_tax", "federal_tax", "state_tax"]),
        (CodesSysteme.Epargne, ["investments", "investment", "savings"]),
        (CodesSysteme.Voyages, ["travel", "hotel", "vacation", "airlines", "air_travel", "lodging"]),
        (CodesSysteme.FraisBancaires, ["fees_and_charges", "provider_fee", "service_fee", "loan_fees", "bank_fees", "bank_fee", "atm_fee", "late_fee", "finance_charge"]),
        (CodesSysteme.RetraitsEspeces, ["atm", "cash", "withdrawal", "cash_withdrawal", "atm_withdrawal"]),
        (CodesSysteme.Revenus, ["income", "paycheck", "salary", "bonus", "investment_income", "interest", "dividends", "pension", "wages"]),
        (CodesSysteme.AutresDepenses, ["gifts_and_donations", "charity", "education", "tuition", "business_services", "legal", "fees"]));

    // Codes MCC isolés.
    private static readonly Dictionary<int, string> ParMcc = new()
    {
        [4111] = CodesSysteme.Transports,
        [4112] = CodesSysteme.Transports,
        [4121] = CodesSysteme.Transports,
        [4131] = CodesSysteme.Transports,
        [4784] = CodesSysteme.Transports,
        [4789] = CodesSysteme.Transports,
        [5541] = CodesSysteme.Transports,
        [5542] = CodesSysteme.Transports,
        [5552] = CodesSysteme.Transports,
        [7523] = CodesSysteme.Transports,
        [7512] = CodesSysteme.Voyages,
        [4411] = CodesSysteme.Voyages,
        [4511] = CodesSysteme.Voyages,
        [4722] = CodesSysteme.Voyages,
        [7011] = CodesSysteme.Voyages,
        [7012] = CodesSysteme.Voyages,
        [5411] = CodesSysteme.Courses,
        [5422] = CodesSysteme.Courses,
        [5441] = CodesSysteme.Courses,
        [5451] = CodesSysteme.Courses,
        [5462] = CodesSysteme.Courses,
        [5499] = CodesSysteme.Courses,
        [5811] = CodesSysteme.RestaurantsSorties,
        [5812] = CodesSysteme.RestaurantsSorties,
        [5813] = CodesSysteme.RestaurantsSorties,
        [5814] = CodesSysteme.RestaurantsSorties,
        [5912] = CodesSysteme.Sante,
        [5122] = CodesSysteme.Sante,
        [4899] = CodesSysteme.Abonnements,
        [5968] = CodesSysteme.Abonnements,
        [4814] = CodesSysteme.Factures,
        [4816] = CodesSysteme.Factures,
        [4900] = CodesSysteme.Factures,
        [6300] = CodesSysteme.Assurances,
        [5960] = CodesSysteme.Assurances,
        [9311] = CodesSysteme.ImpotsTaxes,
        [9222] = CodesSysteme.ImpotsTaxes,
        [9399] = CodesSysteme.ImpotsTaxes,
        [6011] = CodesSysteme.RetraitsEspeces,
        [6010] = CodesSysteme.RetraitsEspeces,
        [6012] = CodesSysteme.FraisBancaires,
        [6051] = CodesSysteme.Epargne,
        [6211] = CodesSysteme.Epargne,
        [7832] = CodesSysteme.Loisirs,
        [7841] = CodesSysteme.Loisirs,
        [7922] = CodesSysteme.Loisirs,
        [7929] = CodesSysteme.Loisirs,
        [7932] = CodesSysteme.Loisirs,
        [7933] = CodesSysteme.Loisirs,
        [7941] = CodesSysteme.Loisirs,
        [7991] = CodesSysteme.Loisirs,
        [7992] = CodesSysteme.Loisirs,
        [7994] = CodesSysteme.Loisirs,
        [7996] = CodesSysteme.Loisirs,
        [7997] = CodesSysteme.Loisirs,
        [7998] = CodesSysteme.Loisirs,
        [7999] = CodesSysteme.Loisirs,
        [5815] = CodesSysteme.Loisirs,
        [5816] = CodesSysteme.Loisirs,
        [5817] = CodesSysteme.Loisirs,
        [5818] = CodesSysteme.Loisirs,
        [8011] = CodesSysteme.Sante,
        [8021] = CodesSysteme.Sante,
        [8031] = CodesSysteme.Sante,
        [8041] = CodesSysteme.Sante,
        [8042] = CodesSysteme.Sante,
        [8043] = CodesSysteme.Sante,
        [8049] = CodesSysteme.Sante,
        [8050] = CodesSysteme.Sante,
        [8062] = CodesSysteme.Sante,
        [8071] = CodesSysteme.Sante,
        [8099] = CodesSysteme.Sante,
        [6513] = CodesSysteme.Loyer,
        [8220] = CodesSysteme.AutresDepenses,
        [8211] = CodesSysteme.AutresDepenses,
        [8299] = CodesSysteme.AutresDepenses,
        [8398] = CodesSysteme.AutresDepenses,
    };

    // Catégorie système par défaut, ou null.
    public static string? Pour(string? categorieFournisseur, string? codeMcc)
    {
        if (categorieFournisseur is not null && ParCategorie.TryGetValue(categorieFournisseur.Trim(), out var code))
        {
            return code;
        }

        if (codeMcc is not { Length: 4 } || !int.TryParse(codeMcc, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var mcc))
        {
            return null;
        }

        return mcc switch
        {
            _ when ParMcc.TryGetValue(mcc, out var parCode) => parCode,
            >= 3000 and <= 3350 => CodesSysteme.Voyages,
            >= 3351 and <= 3500 => CodesSysteme.Transports,
            >= 3501 and <= 3999 => CodesSysteme.Voyages,
            >= 5300 and <= 5399 => CodesSysteme.Shopping,
            >= 5600 and <= 5699 => CodesSysteme.Shopping,
            >= 5700 and <= 5799 => CodesSysteme.Shopping,
            >= 5900 and <= 5999 => CodesSysteme.Shopping,
            _ => null,
        };
    }

    // Table « code du fournisseur → catégorie système ».
    private static Dictionary<string, string> Construire(params (string Code, string[] Fournisseur)[] lignes)
    {
        var table = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (code, fournisseur) in lignes)
        {
            foreach (var categorie in fournisseur)
            {
                table.Add(categorie, code);
            }
        }

        return table;
    }
}

// Classement d'un paiement selon RG-CLA-01, hors choix de l'utilisateur : la règle de son marchand, sinon la
// correspondance par défaut, sinon « À classer ».
public sealed class Classeur(IReadOnlyDictionary<string, Guid> reglesParMarchand, IReadOnlyDictionary<string, Guid> categoriesSysteme)
{
    // Catégorie et origine de la catégorie.
    public (Guid IdCategorie, SourceCategorie Source) Classer(string? cleMarchand, string? categorieFournisseur, string? codeMcc)
    {
        if (cleMarchand is not null && reglesParMarchand.TryGetValue(cleMarchand, out var regle))
        {
            return (regle, SourceCategorie.Regle);
        }

        return (ParDefaut(categorieFournisseur, codeMcc), SourceCategorie.Defaut);
    }

    // Catégorie par défaut, sans règle.
    public Guid ParDefaut(string? categorieFournisseur, string? codeMcc) =>
        categoriesSysteme[CorrespondanceDefaut.Pour(categorieFournisseur, codeMcc) ?? CodesSysteme.AClasser];
}
