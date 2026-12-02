using Domain.Entities.Operaciones;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Persistance.Configurations.Operaciones;

internal sealed class SolicitudAmbulanciaConfiguration : IEntityTypeConfiguration<SolicitudAmbulancia>
{
    public void Configure(EntityTypeBuilder<SolicitudAmbulancia> builder)
    {
        builder.ToTable("evento_solicitud_ambulancia", Schemas.Operaciones);
        builder.HasKey(s => s.Id);

        builder.Property(s => s.Comentario).HasMaxLength(SolicitudAmbulancia.ComentarioMaxLength);
        builder.Ignore(s => s.Pendiente);

        // Referencias a otros agregados: nunca en cascada
        builder.HasOne<Unidad>()
            .WithMany()
            .HasForeignKey(s => s.UnidadId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Agente>()
            .WithMany()
            .HasForeignKey(s => s.AgenteId)
            .OnDelete(DeleteBehavior.Restrict);

        // La central consulta las pendientes
        builder.HasIndex(s => new { s.AtendidaUtc, s.EventoId });

        // Garantía en BD además del dominio: una sola pendiente por evento
        builder.HasIndex(s => s.EventoId)
            .IsUnique()
            .HasFilter("[AtendidaUtc] IS NULL")
            .HasDatabaseName("UX_evento_solicitud_ambulancia_pendiente");
    }
}
