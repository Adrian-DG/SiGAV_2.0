using Domain.Entities.Operaciones;
using Domain.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Persistance.Operaciones;

public class EventoRepository(SiGAVContext context) : IEventoRepository
{
    public Task<Evento?> GetByIdAsync(int id, CancellationToken cancellationToken = default)
        => context.Eventos
            .Include(e => e.Unidades)
            .Include(e => e.SolicitudesAmbulancia)
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

    public Task<Evento?> GetParaEvidenciasAsync(int id, CancellationToken cancellationToken = default)
        => context.Eventos
            .Include(e => e.Unidades)
            .Include(e => e.Ciudadanos)
            .Include(e => e.Vehiculos)
            .Include(e => e.Evidencias)
            .AsSplitQuery()
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

    public Task<Evento?> GetParaActualizarAsync(int id, CancellationToken cancellationToken = default)
        => context.Eventos
            .Include(e => e.Unidades)
            .Include(e => e.Tipos)
            .Include(e => e.Ciudadanos).ThenInclude(c => c.Tipos)
            .Include(e => e.Vehiculos).ThenInclude(v => v.Tipos)
            .Include(e => e.Evidencias)
            .AsSplitQuery()
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

    public Task<Evento?> GetConPersonasAsync(int id, CancellationToken cancellationToken = default)
        => context.Eventos
            .Include(e => e.Ciudadanos)
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

    public Task<int?> GetIdByRequestIdAsync(Guid requestId, CancellationToken cancellationToken = default)
        => context.Eventos
            .Where(e => e.RequestId == requestId)
            .Select(e => (int?)e.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public void Add(Evento evento) => context.Eventos.Add(evento);
}
