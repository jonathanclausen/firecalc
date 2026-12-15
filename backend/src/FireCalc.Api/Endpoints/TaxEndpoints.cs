using System.Security.Claims;
using FireCalc.Api.Auth;
using FireCalc.Api.Data;
using FireCalc.Api.Tax;
using Microsoft.EntityFrameworkCore;

namespace FireCalc.Api.Endpoints;

public static class TaxEndpoints
{
    public record SaveTaxSettingsRequest(bool? Married, decimal? CarriedLoss, decimal? StockSavingsCarriedTax, decimal? CapitalIncomeRatePct);
    /// <summary>A category, or null to go back to the automatic guess.</summary>
    public record SetTaxCategoryRequest(TaxCategory? Category);

    public static void MapTaxEndpoints(this RouteGroupBuilder api)
    {
        var tax = api.MapGroup("/tax");

        // An estimate of a year's tax on investments, as if the year ended today for the current year.
        tax.MapGet("/{year:int}", async (int year, ClaimsPrincipal principal, FireCalcDbContext db, TaxService service, CancellationToken ct) =>
        {
            if (!ValidYear(year)) return Results.NotFound();
            var user = await db.GetOrCreateUserAsync(principal, ct);
            return Results.Ok(await service.BuildAsync(user, year, ct));
        });

        tax.MapPut("/{year:int}/settings", async (int year, SaveTaxSettingsRequest req, ClaimsPrincipal principal, FireCalcDbContext db, CancellationToken ct) =>
        {
            if (!ValidYear(year)) return Results.NotFound();
            var v = new Validation()
                .Check(req.CarriedLoss is null or >= 0 and < 1_000_000_000, "carriedLoss", "Enter a loss of 0 or more.")
                .Check(req.StockSavingsCarriedTax is null or >= 0 and < 1_000_000_000, "stockSavingsCarriedTax", "Enter an amount of 0 or more.")
                .Check(req.CapitalIncomeRatePct is null or >= 0 and <= 60, "capitalIncomeRatePct", "The rate must be between 0 and 60 %.");
            if (!v.IsValid) return v.Problem();

            var user = await db.GetOrCreateUserAsync(principal, ct);
            var settings = await db.TaxSettings.SingleOrDefaultAsync(s => s.UserId == user.Id && s.Year == year, ct);
            if (settings is null) db.TaxSettings.Add(settings = new TaxSettings { UserId = user.Id, Year = year });
            if (req.Married is { } married) settings.Married = married;
            if (req.CarriedLoss is { } loss) settings.CarriedLoss = Math.Round(loss, 2);
            if (req.StockSavingsCarriedTax is { } carried) settings.StockSavingsCarriedTax = Math.Round(carried, 2);
            if (req.CapitalIncomeRatePct is { } rate) settings.CapitalIncomeRatePct = Math.Round(rate, 2);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new TaxSettingsDto(settings.Married, settings.CarriedLoss, settings.StockSavingsCarriedTax, settings.CapitalIncomeRatePct));
        });

        tax.MapPut("/instruments/{id:guid}", async (Guid id, SetTaxCategoryRequest req, ClaimsPrincipal principal, FireCalcDbContext db, CancellationToken ct) =>
        {
            var user = await db.GetOrCreateUserAsync(principal, ct);
            var owned = await db.Transactions.AnyAsync(t => t.InstrumentId == id && db.Accounts.Any(a => a.Id == t.AccountId && a.UserId == user.Id), ct);
            if (!owned) return Results.NotFound();

            var choice = await db.InstrumentTaxChoices.SingleOrDefaultAsync(c => c.UserId == user.Id && c.InstrumentId == id, ct);
            if (req.Category is null)
            {
                if (choice is not null) db.InstrumentTaxChoices.Remove(choice);
            }
            else
            {
                if (choice is null) db.InstrumentTaxChoices.Add(choice = new InstrumentTaxChoice { UserId = user.Id, InstrumentId = id });
                choice.Category = req.Category.Value;
            }
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static bool ValidYear(int year) => year >= 2020 && year <= DateTime.UtcNow.Year;
}
