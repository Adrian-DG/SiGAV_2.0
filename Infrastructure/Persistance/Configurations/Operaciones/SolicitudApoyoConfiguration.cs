using Domain.Entities.Operaciones;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Persistance.Configurations.Operaciones;

internal sealed class SolicitudApoyoConfiguration : IEntityTypeConfiguration<SolicitudApoyo>
{
    public void Configure(EntityTypeBuilder<SolicitudApoyo> builder)
    {
        builder.ToTable("evento_solicitud_apoyo", Schemas.Operaciones);
        builder.HasKey(s => s.Id);

        builder.Property(s => s.Comentario).HasMaxLength(SolicitudApoyo.ComentarioMaxLength);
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

        // Prehospitalaria y el call center consultan las pendientes de su tipo
        builder.HasIndex(s => new { s.AtendidaUtc, s.Tipo, s.EventoId });

        // Garantía en BD además del dominio: una sola pendiente por tipo en cada evento
        builder.HasIndex(s => new { s.EventoId, s.Tipo })
            .IsUnique()
            .HasFilter("[AtendidaUtc] IS NULL")
            .HasDatabaseName("UX_evento_solicitud_apoyo_pendiente");
    }
}
