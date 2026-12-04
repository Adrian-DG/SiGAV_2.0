using Domain.Entities.Historico;
using Domain.Entities.Operaciones;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Persistance.Configurations.Historico;

/// <summary>
/// Historial de los eventos (historico.eventos_historial): una fila por cambio, solo se insertan. Las columnas fijas
/// son las que se filtran y ordenan; lo propio de cada acción va en Datos (JSON, nvarchar(max) en SQL Server
/// y TEXT en SQLite; se consulta con JSON_VALUE / json_extract). El JSON lo arma siempre el dominio, por eso
/// no lleva un CHECK de validez, que además difiere entre proveedores.
/// </summary>
internal sealed class EventoHistorialConfiguration : IEntityTypeConfiguration<EventoHistorial>
{
    public void Configure(EntityTypeBuilder<EventoHistorial> builder)
    {
        // No "eventos": SQLite (desarrollo) ignora los esquemas y chocaría con operaciones.eventos
        builder.ToTable("eventos_historial", Schemas.Historico);
        builder.HasKey(h => h.Id);

        // Registro de auditoría: el evento nunca se borra (se anula) y su historial tampoco
        builder.HasOne<Evento>()
            .WithMany(e => e.Historial)
            .HasForeignKey(h => h.EventoId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(h => h.Motivo).HasMaxLength(EventoHistorial.MotivoMaxLength);
        builder.Property(h => h.Datos).IsRequired();
        builder.Ignore(h => h.AutorCompleto);

        // Línea de tiempo e historial de un evento; búsquedas por acción (indicadores) y por usuario (auditoría)
        builder.HasIndex(h => new { h.EventoId, h.FechaUtc });
        builder.HasIndex(h => new { h.Accion, h.FechaUtc });
        builder.HasIndex(h => h.UsuarioId);
    }
}
