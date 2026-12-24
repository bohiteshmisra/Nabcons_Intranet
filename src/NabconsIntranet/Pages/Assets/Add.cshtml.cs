using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;

namespace NabconsIntranet.Pages.Assets;

public sealed class AssetFormModel
{
    public AssetInput Input { get; init; } = new();
    public bool Edit { get; init; }
    public List<AssetType> Types { get; init; } = new();
    public List<OfficeOption> Offices { get; init; } = new();
}

/// <summary>Add to stock without assigning (DD-09 §4.1): the ITC group, IT Approvers and custodians.</summary>
public class AddModel : AssetPage
{
    [BindProperty] public AssetInput Input { get; set; } = new();
    public List<string> Errors { get; private set; } = new();
    public List<AssetUnit>? Preview { get; private set; }
    public AssetFormModel Form => new() { Input = Input, Types = Repo.Types(), Offices = Repo.Offices().Where(o => Access.CanAddAt(User, o.Id)).ToList() };

    public IActionResult OnGet(long? like)
    {
        if (!Access.CanAdd(User)) return NotFound();
        // "Add another": keeps the common details of the asset just added
        if (like is long id && Repo.Get(id) is { } a && a.AddedByName == Infrastructure.UserExtensions.DisplayName(User) && Access.CanSee(a, User))
            Input = new() { TypeId = a.TypeId, Make = a.Make, Model = a.Model, OwnerOrg = a.OwnerOrg, OfficeId = a.OfficeId, StoragePlace = a.StoragePlace, Condition = a.Condition, Vendor = a.Vendor, PoRef = a.PoRef, PurchaseDate = a.PurchaseDate, PurchaseValue = Infrastructure.Paise.Plain(a.PurchasePaise), WarrantyEnd = a.WarrantyEnd };
        else Input.OfficeId = Repo.OfficeOf(Access.StaffIdOf(User) is long s ? Repo.Staff(s) : null)?.Id ?? 0;
        return Page();
    }

    public IActionResult OnPost(bool save)
    {
        if (!Access.CanAdd(User)) return NotFound();
        try
        {
            if (!save)
            {
                var units = Reg.ParseUnits(Input, Repo.Types().FirstOrDefault(t => t.Id == Input.TypeId) ?? throw new WorkflowException("Choose an asset type from the list."));
                Errors = units.Where(x => x.Errors.Count > 0).Select(x => $"Line {x.Line}: {string.Join("; ", x.Errors)}.").ToList();
                if (Errors.Count == 0) Preview = units;
                return Page();
            }
            var ids = Reg.AddToStock(Input, User);
            Flash(ids.Count == 1 ? $"Added to stock as {Repo.Get(ids[0])!.Ref}, not assigned to anyone." : $"{ids.Count} assets added to stock, not assigned to anyone.");
            return Redirect($"/Assets/Stock?added={ids[0]}");
        }
        catch (AssetErrorsException e) { Errors = e.Errors; }
        catch (WorkflowException e) { Errors = new() { e.Message }; }
        return Page();
    }
}
