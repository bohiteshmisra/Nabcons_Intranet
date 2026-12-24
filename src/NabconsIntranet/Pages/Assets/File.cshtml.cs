using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Pages.Assets;

public class FileModel(FileStore store, AuditService audit) : AssetPage
{
    public IActionResult OnGet(long id)
    {
        if (Repo.FileOf(id) is not { } f || Repo.Request(f.RequestId) is not { } r || !Repo.CanSee(r, User) || store.OpenRead(f.StoredPath) is not { } s) return NotFound();
        audit.Log("Asset.FileDownloaded", "AssetRequest", r.Id, f.OriginalFileName);
        return File(s, f.ContentType, f.OriginalFileName);
    }
}
