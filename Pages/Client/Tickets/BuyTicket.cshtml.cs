using Agroskalka.Data;
using Agroskalka.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Stripe.Checkout;
using System.Security.Claims;
using System.Security.Cryptography;

namespace Agroskalka.Pages.Tickets;

[Authorize]
[EnableRateLimiting("buy-ticket")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class BuyTicketModel : PageModel
{
    private readonly AppDbContext _context;

    public BuyTicketModel(AppDbContext context)
    {
        _context = context;
    }

    [BindProperty]
    public DateOnly SelectedDate { get; set; } = DateOnly.FromDateTime(DateTime.Today);

    [BindProperty]
    public int BabiesCount { get; set; }

    [BindProperty]
    public int KidsCount { get; set; }

    [BindProperty]
    public int AdultsCount { get; set; }

    [BindProperty]
    public int SeniorsCount { get; set; }

    [BindProperty]
    public bool UseKdrDiscount { get; set; }

    public List<Tariff> ActiveTariffs { get; set; } = new();
    public List<Schedule> ActiveSchedules { get; set; } = new();

    public async Task OnGetAsync()
    {
        await LoadDataAsync();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await LoadDataAsync();

        if (!ModelState.IsValid)
            return Page();

        if (SelectedDate < DateOnly.FromDateTime(DateTime.Today))
        {
            ModelState.AddModelError(nameof(SelectedDate), "Nie można kupić biletu na dzień, który już minął.");
            return Page();
        }

        // Nie ufamy wartościom liczników przesłanym z przeglądarki.
        long totalGuests = (long)BabiesCount + KidsCount + AdultsCount + SeniorsCount;
        if (BabiesCount < 0 || KidsCount < 0 || AdultsCount < 0 || SeniorsCount < 0 || totalGuests > 100)
        {
            ModelState.AddModelError(string.Empty, "Podaj poprawną liczbę gości (maksymalnie 100 osób).");
            return Page();
        }

        var selectedDateTime = SelectedDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        // 1. Weryfikacja harmonogramu
        var dayOfWeek = SelectedDate.DayOfWeek;
        var schedule = await _context.Schedules
            .FirstOrDefaultAsync(s =>
                s.ValidFrom <= selectedDateTime &&
                s.ValidTo >= selectedDateTime &&
                (
                    (dayOfWeek == DayOfWeek.Monday && s.Monday) ||
                    (dayOfWeek == DayOfWeek.Tuesday && s.Tuesday) ||
                    (dayOfWeek == DayOfWeek.Wednesday && s.Wednesday) ||
                    (dayOfWeek == DayOfWeek.Thursday && s.Thursday) ||
                    (dayOfWeek == DayOfWeek.Friday && s.Friday) ||
                    (dayOfWeek == DayOfWeek.Saturday && s.Saturday) ||
                    (dayOfWeek == DayOfWeek.Sunday && s.Sunday)
                ));

        if (schedule == null)
        {
            ModelState.AddModelError("SelectedDate", "W wybranym dniu park jest nieczynny.");
            return Page();
        }

        // 2. Weryfikacja taryfy
        var tariff = await _context.Tariffs
            .FirstOrDefaultAsync(t =>
                t.IsActive &&
                t.ValidFrom <= selectedDateTime &&
                t.ValidTo >= selectedDateTime);

        if (tariff == null)
        {
            ModelState.AddModelError("SelectedDate", "Brak aktywnego cennika na wybrany dzień.");
            return Page();
        }

        // 3. Walidacja liczby gości i obliczenie kwoty
        decimal basePrice = (KidsCount * tariff.KidPrice) +
                            (AdultsCount * tariff.AdultPrice) +
                            (SeniorsCount * tariff.SeniorPrice);

        // Kwotę liczymy na serwerze z procentu zapisanego w cenniku dla wybranej daty.
        if (tariff.KdrDiscountPercent is < 0 or > 99)
        {
            ModelState.AddModelError(string.Empty, "Nieprawidłowa konfiguracja zniżki KDR.");
            return Page();
        }

        bool applyKdrDiscount = UseKdrDiscount && tariff.KdrDiscountPercent > 0;
        decimal discount = applyKdrDiscount
            ? Math.Round(basePrice * tariff.KdrDiscountPercent / 100m, 2, MidpointRounding.AwayFromZero)
            : 0m;
        decimal totalPrice = basePrice - discount;

        if (KidsCount <= 0 && AdultsCount <= 0 && SeniorsCount <= 0)
        {
            ModelState.AddModelError("", "Musisz wybrać przynajmniej jeden płatny bilet.");
            return Page();
        }

        // 4. Wygenerowanie unikalnego kodu biletu
        string ticketCode;
        do
        {
            ticketCode = GenerateTicketCode();
        }
        while (await _context.Tickets.AnyAsync(t => t.Code == ticketCode));

        // 5. Zapis rekordu Ticket ze statusem IsPaid = false
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier)
                              ?? User.FindFirstValue("UserId"); // zabezpieczenie, jeśli używasz własnego claima

        if (!int.TryParse(userIdClaim, out int currentUserId))
        {
            return Challenge(); // Przekieruje do strony logowania, jeśli sesja wygasła
        }

        var ticket = new Ticket
        {
            Code = ticketCode,
            TariffId = tariff.Id,
            UserId = currentUserId, // Docelowo z zalogowanego użytkownika
            Price = totalPrice,
            Date = SelectedDate,
            KidsNumber = KidsCount,
            AdultsNumber = AdultsCount,
            SeniorsNumber = SeniorsCount,
            BabiesNumber = BabiesCount,
            IsPaid = false, // Oczekuje na płatność
            IsChecked = false,
            HasDiscount = applyKdrDiscount
        };

        _context.Tickets.Add(ticket);
        await _context.SaveChangesAsync();

        // 6. Utworzenie sesji Stripe Checkout
        var domain = $"{Request.Scheme}://{Request.Host}";

        var options = new SessionCreateOptions
        {
            //PaymentMethodTypes = new List<string> { "card", "blik", "p24" },
            Mode = "payment",
            // Stripe sam podmieni {CHECKOUT_SESSION_ID} na losowy token sesji
            SuccessUrl = $"{domain}/Client/Tickets/PaymentResult?sessionId={{CHECKOUT_SESSION_ID}}",
            CancelUrl = $"{domain}/Client/Tickets/PaymentResult?sessionId={{CHECKOUT_SESSION_ID}}&canceled=true",
            Metadata = new Dictionary<string, string>
            {
                { "ticket_id", ticket.Id.ToString() },
                { "ticket_code", ticket.Code },
                { "kdr_discount_percent", applyKdrDiscount ? tariff.KdrDiscountPercent.ToString() : "0" }
            },
            LineItems = new List<SessionLineItemOptions>
            {
                new SessionLineItemOptions
                {
                    PriceData = new SessionLineItemPriceDataOptions
                    {
                        Currency = "pln",
                        // Stripe operuje w groszach (long), dlatego mnożymy przez 100
                        UnitAmount = (long)(totalPrice * 100),
                        ProductData = new SessionLineItemPriceDataProductDataOptions
                        {
                            Name = $"Bilet wstępu do Agroskałki ({SelectedDate:dd.MM.yyyy})",
                            Description = $"Kod biletu: {ticket.Code} | Dorośli: {AdultsCount}, Dzieci: {KidsCount}, Seniorzy: {SeniorsCount}, Maluchy <90cm: {BabiesCount}"
                        }
                    },
                    Quantity = 1
                }
            }
        };

        var service = new SessionService();
        Session session = await service.CreateAsync(options);

        // Przekierowanie użytkownika na bramkę płatności Stripe
        Response.Headers.Location = session.Url;
        return new StatusCodeResult(303);
    }

    private async Task LoadDataAsync()
    {
        ActiveTariffs = await _context.Tariffs.Where(t => t.IsActive).ToListAsync();
        ActiveSchedules = await _context.Schedules.ToListAsync();
    }

    private static string GenerateTicketCode()
    {
        const string chars = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        string raw = RandomNumberGenerator.GetString(chars, 6);
        return $"{raw[..3]}-{raw[3..]}";
    }
}