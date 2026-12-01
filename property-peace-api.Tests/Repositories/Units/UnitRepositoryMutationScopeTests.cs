using brownstone_hub_api.Dtos.Unit;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Models;
using brownstone_hub_api.Repositories.Units;
using brownstone_hub_api.Tests.Helpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace brownstone_hub_api.Tests.Repositories.Units;

public sealed class UnitRepositoryMutationScopeTests : IDisposable
{
    private readonly Data.DataContext _context = DbContextFactory.Create();

    public void Dispose() => _context.Dispose();

    [Fact]
    public async Task Legacy_update_and_explicit_update_cannot_switch_existing_unit_mode()
    {
        var property = PropertyWithUnit(301, 10, 3001, "Short stay");
        property.Units.Single().RentalMode = ERentalMode.ShortTerm;
        _context.Properties.Add(property);
        await _context.SaveChangesAsync();
        var repository = Repository();
        await repository.UpdateUnitForMutationAsync(new UpdateUnitDto
        {
            Id = 3001, PropertyId = 301, Name = "Renamed"
        }, 10);
        Assert.Equal(ERentalMode.ShortTerm, (await _context.Units.AsNoTracking().SingleAsync(u => u.Id == 3001)).RentalMode);
        await repository.UpdateUnitForMutationAsync(new UpdateUnitDto
        {
            Id = 3001, PropertyId = 301, Name = "Renamed again", RentalMode = ERentalMode.LongTerm
        }, 10);
        Assert.Equal(ERentalMode.ShortTerm, (await _context.Units.AsNoTracking().SingleAsync(u => u.Id == 3001)).RentalMode);
    }

    [Fact]
    public async Task Scoped_update_mutates_only_exact_organization_and_preserves_property_id()
    {
        var ownProperty = PropertyWithUnit(101, 10, 1001, "Original");
        var secondOwnProperty = PropertyWithUnit(102, 10, 1002, "Second");
        _context.Properties.AddRange(ownProperty, secondOwnProperty);
        await _context.SaveChangesAsync();
        var repository = Repository();

        var result = await repository.UpdateUnitForMutationAsync(new UpdateUnitDto
        {
            Id = 1001,
            PropertyId = 102,
            Name = "Updated"
        }, 10);

        result.Should().NotBeNull();
        result!.PropertyId.Should().Be(101);
        var persisted = await _context.Units.AsNoTracking().SingleAsync(unit => unit.Id == 1001);
        persisted.PropertyId.Should().Be(101);
        persisted.Name.Should().Be("Updated");
    }

    [Fact]
    public async Task Details_only_update_preserves_existing_amenities_and_utilities()
    {
        var property = PropertyWithUnit(401, 10, 4001, "Original");
        var unit = property.Units.Single();
        unit.Amenities!.Add(new Amenity { Id = 1, Label = "Laundry", Value = "In unit" });
        unit.IncludedUtility!.Add(new IncludedUtility { Id = 1, Label = "Water", Value = "Included" });
        _context.Properties.Add(property);
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();

        var updated = await Repository().UpdateUnitForMutationAsync(new UpdateUnitDto
        {
            Id = 4001, PropertyId = 401, Name = "Updated", Bedrooms = "3", UpdateDetailsOnly = true
        }, 10);

        updated.Should().NotBeNull();
        updated!.Name.Should().Be("Updated");
        updated.Bedrooms.Should().Be("3");
        var persisted = await _context.Units.AsNoTracking().Include(u => u.Amenities)
            .Include(u => u.IncludedUtility).SingleAsync(u => u.Id == 4001);
        persisted.Amenities.Should().ContainSingle(a => a.Id == 1 && a.Label == "Laundry" && a.Value == "In unit");
        persisted.IncludedUtility.Should().ContainSingle(u => u.Id == 1 && u.Label == "Water" && u.Value == "Included");
    }

    [Fact]
    public async Task Scoped_lookup_and_update_hide_foreign_unit_and_do_not_mutate()
    {
        var foreignProperty = PropertyWithUnit(202, 20, 2002, "Foreign");
        _context.Properties.Add(foreignProperty);
        await _context.SaveChangesAsync();
        var repository = Repository();

        var lookup = await repository.GetUnitByIdForMutationAsync(2002, 10);
        var update = await repository.UpdateUnitForMutationAsync(new UpdateUnitDto
        {
            Id = 2002,
            PropertyId = 202,
            Name = "Compromised"
        }, 10);

        lookup.Should().BeNull();
        update.Should().BeNull();
        (await _context.Units.AsNoTracking().SingleAsync(unit => unit.Id == 2002))
            .Name.Should().Be("Foreign");
    }

    private UnitRepository Repository() => new(
        _context,
        NullLogger<UnitRepository>.Instance,
        MapperFactory.Create());

    private static Property PropertyWithUnit(long propertyId, long organizationId, long unitId, string unitName)
    {
        var property = new Property
        {
            Id = propertyId,
            LandlordId = 99,
            OrganizationId = organizationId,
            Name = $"Property {propertyId}",
            StreetAddress = $"{propertyId} Test Street"
        };
        property.Units.Add(new Unit
        {
            Id = unitId,
            PropertyId = propertyId,
            Property = property,
            OrganizationId = organizationId,
            Name = unitName
        });
        return property;
    }
}
