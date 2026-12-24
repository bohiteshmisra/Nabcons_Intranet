using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Pages.Assets;

public class EmployeeModel(Db db) : AssetPage
{
    public StaffMember S { get; private set; } = null!;
    public List<Asset> Held { get; private set; } = new();
    public List<AssetMovement> Past { get; private set; } = new();

    public IActionResult OnGet(long staffId)
    {
        if (!Access.SeesRegister(User) || Repo.Staff(staffId) is not { } s) return NotFound();
        S = s;
        Held = Repo.HeldBy(staffId).Where(a => Access.CanSee(a, User)).ToList();
        Past = db.Query<AssetMovement>($"""
            SELECT v.*, COALESCE(a.Tag, a.TempRef) AS AssetRef FROM AssetMovements v JOIN Assets a ON a.Id = v.AssetId
            WHERE v.FromStaffId = @staffId AND v.ToStaffId IS NOT @staffId AND {Access.RegisterSql(User)} ORDER BY v.Id DESC LIMIT 100
            """, new { staffId });
        return Page();
    }
}
