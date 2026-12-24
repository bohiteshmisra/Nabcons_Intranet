using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Pages.Assets;

public class EditModel : AssetPage
{
    [BindProperty] public AssetInput Input { get; set; } = new();
    public Asset A { get; private set; } = null!;
    public string? Error { get; private set; }
    public AssetFormModel Form => new() { Input = Input, Edit = true, Types = Repo.Types(false) };

    private bool Load(long id) { A = Repo.Get(id)!; return A != null && Access.CanSee(A, User) && Reg.CanEdit(A, User); }

    public IActionResult OnGet(long id)
    {
        if (!Load(id)) return NotFound();
        var inv = A.InvoiceItemId is long i ? HttpContext.RequestServices.GetRequiredService<Db>().Scalar<string>("SELECT Number FROM InwardItems WHERE Id = @i", new { i }) : null;
        Input = new() { TypeId = A.TypeId, Tag = A.Tag, Make = A.Make, Model = A.Model, Description = A.Description, SerialNo = A.SerialNo, Imei1 = A.Imei1, Imei2 = A.Imei2, SimNo = A.SimNo, OwnerOrg = A.OwnerOrg, StoragePlace = A.StoragePlace,
            Vendor = A.Vendor, PoRef = A.PoRef, InvoiceNumber = inv, PurchaseDate = A.PurchaseDate, PurchaseValue = Paise.Plain(A.PurchasePaise), WarrantyEnd = A.WarrantyEnd, AmcEnd = A.AmcEnd, Remarks = A.Remarks };
        return Page();
    }

    public IActionResult OnPost(long id, long rv)
    {
        if (!Load(id)) return NotFound();
        try { Reg.Edit(id, Input, rv, User); Flash("Corrected."); return Redirect($"/Assets/Item/{id}"); }
        catch (WorkflowException e) { Error = e.Message; return Page(); }
    }

    public IActionResult OnPostCancel(long id, long rv, string? reason)
    {
        if (!Load(id)) return NotFound();
        return Do(() => Reg.Cancel(id, reason, rv, User), "Entry cancelled.", $"/Assets/Item/{id}");
    }
}
