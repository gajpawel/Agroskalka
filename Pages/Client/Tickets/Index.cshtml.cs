using System.Security.Claims;
using Agroskalka.Data;
using Agroskalka.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Agroskalka.Pages.Client.Tickets;

[Authorize(Policy = "ClientOnly")]
public class IndexModel : PageModel
{
    private readonly AppDbContext _context;

    public IndexModel(AppDbContext context)
    {
        _context = context;
    }

    public List<Ticket> Tickets { get; private set; } = new();
    public string SelectedTab { get; private set; } = "active";
    public int ActiveTicketCount { get; private set; }
    public int PastTicketCount { get; private set; }
    public int UnpaidTicketCount { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? tab)
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdClaim, out var userId))
        {
            return Challenge();
        }

        SelectedTab = tab?.ToLowerInvariant() switch
        {
            "past" => "past",
            "unpaid" => "unpaid",
            _ => "active"
        };

        var today = DateOnly.FromDateTime(DateTime.Today);
        var allTickets = await _context.Tickets
            .AsNoTracking()
            .Where(t => t.UserId == userId)
            .OrderByDescending(t => t.Date)
            .ThenByDescending(t => t.Id)
            .ToListAsync();

        var activeTickets = allTickets
            .Where(t => t.IsPaid && !t.IsChecked && t.Date >= today)
            .ToList();
        var pastTickets = allTickets
            .Where(t => t.IsPaid && (t.IsChecked || t.Date < today))
            .ToList();
        var unpaidTickets = allTickets
            .Where(t => !t.IsPaid)
            .ToList();

        ActiveTicketCount = activeTickets.Count;
        PastTicketCount = pastTickets.Count;
        UnpaidTicketCount = unpaidTickets.Count;
        Tickets = SelectedTab switch
        {
            "past" => pastTickets,
            "unpaid" => unpaidTickets,
            _ => activeTickets
        };

        return Page();
    }
}
