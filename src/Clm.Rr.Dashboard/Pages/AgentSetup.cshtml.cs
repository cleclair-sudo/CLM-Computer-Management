using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Clm.Rr.Dashboard.Pages;

public sealed class AgentSetupModel(DashboardStore store, AgentStatus status) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public Guid Id { get; set; }

    public Workstation? Workstation { get; private set; }
    public string? Key { get; private set; }

    public IActionResult OnGet()
    {
        Workstation = store.GetSnapshot().Workstations.FirstOrDefault(item => item.Id == Id);
        return Workstation is null ? NotFound() : Page();
    }

    public IActionResult OnPost()
    {
        Workstation = store.GetSnapshot().Workstations.FirstOrDefault(item => item.Id == Id);
        if (Workstation is null)
        {
            return NotFound();
        }

        Key = store.IssueAgentKey(Id);
        status.Clear(Id);
        return Page();
    }
}
