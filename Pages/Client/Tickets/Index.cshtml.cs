using System.Security.Claims;
using Agroskalka.Data;
using Agroskalka.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Stripe.Checkout;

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

    public async Task<IActionResult> OnPostPayAsync(int ticketId)
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdClaim, out var userId))
        {
            return Challenge();
        }

        // 1. Pobranie biletu z weryfikacj¹ w³aœciciela
        var ticket = await _context.Tickets
            .FirstOrDefaultAsync(t => t.Id == ticketId && t.UserId == userId);

        if (ticket == null)
        {
            return NotFound();
        }

        // 2. Zabezpieczenie przed ponown¹ op³at¹ ju¿ op³aconego biletu
        if (ticket.IsPaid)
        {
            return RedirectToPage("./Index", new { tab = "active" });
        }

        // 3. Sprawdzenie, czy termin biletu nie min¹³
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (ticket.Date < today)
        {
            TempData["ErrorMessage"] = $"Termin wa¿noœci biletu {ticket.Code} ({ticket.Date:dd.MM.yyyy}) ju¿ min¹³.";
            return RedirectToPage("./Index", new { tab = "unpaid" });
        }

        // 4. Utworzenie nowej sesji Stripe Checkout (identycznie jak w BuyTicket)
        var domain = $"{Request.Scheme}://{Request.Host}";
        var options = new SessionCreateOptions
        {
            //PaymentMethodTypes = new List<string> { "card", "blik", "p24" },
            Mode = "payment",
            SuccessUrl = $"{domain}/Client/Tickets/PaymentResult?sessionId={{CHECKOUT_SESSION_ID}}",
            CancelUrl = $"{domain}/Client/Tickets/PaymentResult?sessionId={{CHECKOUT_SESSION_ID}}&canceled=true",
            Metadata = new Dictionary<string, string>
            {
                { "ticket_id", ticket.Id.ToString() },
                { "ticket_code", ticket.Code }
            },
            LineItems = new List<SessionLineItemOptions>
            {
                new SessionLineItemOptions
                {
                    PriceData = new SessionLineItemPriceDataOptions
                    {
                        Currency = "pln",
                        UnitAmount = (long)(ticket.Price * 100),
                        ProductData = new SessionLineItemPriceDataProductDataOptions
                        {
                            Name = $"Bilet wstêpu do Agroska³ki ({ticket.Date:dd.MM.yyyy})",
                            Description = $"Kod biletu: {ticket.Code} | Doroœli: {ticket.AdultsNumber}, Dzieci: {ticket.KidsNumber}, Seniorzy: {ticket.SeniorsNumber}, Maluchy 90cm: {ticket.BabiesNumber}"
                        }
                    },
                    Quantity = 1
                }
            }
        };

        var service = new SessionService();
        Session session = await service.CreateAsync(options);

        Response.Headers.Location = session.Url;
        return new StatusCodeResult(303);
    }
}