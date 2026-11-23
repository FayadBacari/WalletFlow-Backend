using WalletFlow.Domain.AccountsAndCategories;

namespace WalletFlow.Application.Categories;

// Une catégorie telle que l'utilisateur la voit : son nom, son budget du mois en centimes, null sans budget, et si c'est
// « Autres ». L'entité reste dans l'Application : la vue n'emporte rien d'autre.
public record CategoryView(Guid Id, string Name, int? MonthlyBudgetInCents, bool IsOtherCategory)
{
    // Donne la vue de cette catégorie.
    public static CategoryView Of(Category category)
    {
        return new CategoryView(category.Id, category.Name, category.MonthlyBudgetInCents, category.IsOtherCategory);
    }
}
