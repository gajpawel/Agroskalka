using System.Security.Claims;
using Agroskalka.Data;
using Agroskalka.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Stripe.Checkout;

namespace Agroskalka.Pages.Client.Tickets;

[Authorize] // Wymaga zalogowania
public class PaymentResultModel : PageModel
{
    private readonly AppDbContext _context;

    public PaymentResultModel(AppDbContext context)
    {
        _context = context;
    }

    public Ticket? Ticket { get; set; }
    public bool IsSuccess { get; set; }

    public async Task<IActionResult> OnGetAsync(string? sessionId, bool canceled = false)
    {
        // 1. Brak tokenu sesji -> odrzucamy
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return RedirectToPage("/Client/Index");
        }

        // 2. Pobranie ID zalogowanego użytkownika z Claims
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdClaim, out int currentUserId))
        {
            return Forbid();
        }

        try
        {
            // 3. Weryfikacja sesji bezpośrednio w API Stripe
            var sessionService = new SessionService();
            var session = await sessionService.GetAsync(sessionId);

            if (session == null ||
                !session.Metadata.TryGetValue("ticket_id", out var ticketIdStr) ||
                !int.TryParse(ticketIdStr, out int ticketId))
            {
                return NotFound();
            }

            // 4. Pobranie biletu TYLKO jeśli należy do zalogowanego użytkownika
            Ticket = await _context.Tickets
                .FirstOrDefaultAsync(t => t.Id == ticketId && t.UserId == currentUserId);

            if (Ticket == null)
            {
                // Bilet nie istnieje lub należy do kogoś innego
                return Forbid();
            }

            // Prawdziwy status płatności pochodzi ze Stripe / bazy, a nie z parametru w URL
            long expectedCents = (long)(Ticket.Price * 100m);
            bool amountMatches = session.AmountTotal == expectedCents &&
                string.Equals(session.Currency, "pln", StringComparison.OrdinalIgnoreCase);
            IsSuccess = !canceled && amountMatches && (session.PaymentStatus == "paid" || Ticket.IsPaid);

            return Page();
        }
        catch
        {
            // Niepoprawny lub sfałszowany sessionId
            return RedirectToPage("/Client/Index");
        }
    }
}