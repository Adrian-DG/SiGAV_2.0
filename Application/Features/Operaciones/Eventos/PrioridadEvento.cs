using Application.Contracts;
using Domain.Entities.Operaciones;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Operaciones.Eventos;

/// <summary>
/// Prioridad automática de un evento (<see cref="Evento.AplicarPrioridadAutomatica"/>): el dominio solo
/// conoce los Ids de los tipos, aquí se averigua si alguno es un accidente.
/// </summary>
internal static class PrioridadEvento
{
    public static async Task AplicarAsync(IReadDbContext db, Evento evento, DateTime ahoraUtc, CancellationToken cancellationToken)
    {
        var ids = evento.TipoEventoIds.ToList();
        var esAccidente = await db.TiposEvento
            .AnyAsync(t => ids.Contains(t.Id) && t.Categoria == CategoriaEventoEnum.ACCIDENTE, cancellationToken);
        evento.AplicarPrioridadAutomatica(esAccidente, ahoraUtc);
    }
}
