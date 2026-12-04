using Domain.Entities.Operaciones;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Persistance.Configurations.Operaciones;

internal sealed class ServicioGruaConfiguration : IEntityTypeConfiguration<ServicioGrua>
{
    public void Configure(EntityTypeBuilder<ServicioGrua> builder)
    {
        builder.ToTable("evento_servicio_grua", Schemas.Operaciones);
        builder.HasKey(s => s.Id);

        builder.Property(s => s.Placa).HasMaxLength(ServicioGrua.PlacaMaxLength);
        builder.Property(s => s.Vehiculo).HasMaxLength(ServicioGrua.VehiculoMaxLength);
        builder.Property(s => s.Destino).HasMaxLength(ServicioGrua.DestinoMaxLength).IsRequired();
        builder.Property(s => s.Comentario).HasMaxLength(ServicioGrua.ComentarioMaxLength);

        // Referencias a otros agregados: nunca en cascada
        builder.HasOne<Unidad>()
            .WithMany()
            .HasForeignKey(s => s.UnidadId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Agente>()
            .WithMany()
            .HasForeignKey(s => s.AgenteId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(s => s.EventoId);
        // Idempotencia de la app
        builder.HasIndex(s => s.RequestId)
            .IsUnique()
            .HasFilter("[RequestId] IS NOT NULL");
    }
}
