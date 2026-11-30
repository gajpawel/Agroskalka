using Agroskalka.Data;
using Agroskalka.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Agroskalka.Pages.Admin.Tariffs
{
    public class IndexModel : PageModel
    {
        private readonly AppDbContext _context;

        public IndexModel(AppDbContext context)
        {
            _context = context;
        }

        public IList<Tariff> Tariffs { get; set; } = default!;
        public HashSet<int> TariffsWithTickets { get; set; } = new();

        [TempData]
        public string? ErrorMessage { get; set; }

        public async Task OnGetAsync()
        {
            Tariffs = await _context.Tariffs
                .OrderByDescending(t => t.ValidFrom)
                .ToListAsync();

            TariffsWithTickets = (await _context.Tickets
                .Select(t => t.TariffId)
                .Distinct()
                .ToListAsync())
                .ToHashSet();
        }

        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            var tariff = await _context.Tariffs.FindAsync(id);
            if (tariff == null) return RedirectToPage();

            if (await _context.Tariffs.CountAsync() <= 1)
            {
                ErrorMessage = "Nie można usunąć jedynego cennika w systemie.";
                return RedirectToPage();
            }

            var hasTickets = await _context.Tickets.AnyAsync(t => t.TariffId == id);
            if (hasTickets)
            {
                ErrorMessage = "Nie można usunąć tego cennika, ponieważ zostały już na niego sprzedane bilety.";
                return RedirectToPage();
            }

            var previousTariff = await _context.Tariffs
                .Where(t => t.Id != tariff.Id && t.ValidFrom <= tariff.ValidFrom)
                .OrderByDescending(t => t.ValidFrom)
                .ThenByDescending(t => t.Id)
                .FirstOrDefaultAsync();

            if (previousTariff != null)
            {
                previousTariff.ValidTo = tariff.ValidTo;
            }

            _context.Tariffs.Remove(tariff);

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (
                ex.InnerException is PostgresException pgEx &&
                pgEx.SqlState is PostgresErrorCodes.RestrictViolation or PostgresErrorCodes.ForeignKeyViolation)
            {
                ErrorMessage = "Nie można usunąć tego cennika, ponieważ w międzyczasie powiązano z nim bilet.";
            }

            return RedirectToPage();
        }
    }
}