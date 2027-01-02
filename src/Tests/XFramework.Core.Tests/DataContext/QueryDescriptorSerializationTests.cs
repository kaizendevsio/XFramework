using System;
using System.Linq;
using FluentAssertions;
using MemoryPack;
using NUnit.Framework;
using XFramework.Domain.Shared.BusinessObjects;
using XFramework.Domain.Shared.DataContext;
using XFramework.Domain.Shared.Enums;

namespace XFramework.Core.Tests.DataContext;

[TestFixture]
public class QueryDescriptorSerializationTests
{
    [TestCase("99.99")]
    [TestCase("-7.2")]
    [TestCase("0.01")]
    [TestCase("0.0000000000000000000000000001")]
    [TestCase("123456789012345")]
    [TestCase("0")]
    public void QueryFilter_DecimalRoundTrip_PreservesLegacyPrecision(string text)
    {
        var original = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        var filter = new QueryFilter { Value = original };

        filter.InternalValue.Should().Equal(BitConverter.GetBytes((double)original),
            "the existing eight-byte payload must remain readable by .NET 10 clients");
        var restored = MemoryPackSerializer.Deserialize<QueryFilter>(MemoryPackSerializer.Serialize(filter))!;

        restored.Value.Should().Be(original);
    }

    [TestCase("en-US")]
    [TestCase("fr-FR")]
    public void QueryFilter_LegacyDecimalPayload_PreservesAmountAcrossCultures(string culture)
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(culture);
            var filter = new QueryFilter
            {
                Type = "System.Decimal", InternalValue = BitConverter.GetBytes(99.99d)
            };

            filter.Value.Should().Be(99.99m);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [TestCase(DateTimeKind.Utc)]
    [TestCase(DateTimeKind.Local)]
    [TestCase(DateTimeKind.Unspecified)]
    public void QueryFilter_DateTimeRoundTrip_PreservesTicksAndKind(DateTimeKind kind)
    {
        var original = new DateTime(2026, 10, 22, 12, 34, 56, kind).AddTicks(1234567);
        var filter = new QueryFilter
        {
            PropertyName = "ExpiresAt", Operation = QueryFilterOperation.GreaterThan, Value = original
        };

        var assigned = (DateTime)filter.Value!;
        assigned.Ticks.Should().Be(original.Ticks);
        assigned.Kind.Should().Be(kind, "filter assignment must not erase UTC before serialization");
        BitConverter.ToInt64(filter.InternalValue!, 0).Should().Be(original.Ticks,
            "the existing ticks prefix remains readable by legacy consumers");

        var descriptor = new QueryDescriptor { EntityTypeName = "Session", Filters = [filter] };
        var restored = MemoryPackSerializer.Deserialize<QueryDescriptor>(MemoryPackSerializer.Serialize(descriptor))!;
        var value = (DateTime)restored.Filters.Single().Value!;
        value.Ticks.Should().Be(original.Ticks);
        value.Kind.Should().Be(kind);
    }

    [Test]
    public void QueryFilter_LegacyDateTimePayload_RemainsUnspecifiedWithoutGuessingTimezone()
    {
        var original = new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Unspecified);
        var filter = new QueryFilter
        {
            Type = "System.DateTime", InternalValue = BitConverter.GetBytes(original.Ticks)
        };

        var restored = MemoryPackSerializer.Deserialize<QueryFilter>(MemoryPackSerializer.Serialize(filter))!;
        var value = (DateTime)restored.Value!;
        value.Ticks.Should().Be(original.Ticks);
        value.Kind.Should().Be(DateTimeKind.Unspecified);
    }

    [Test]
    public void QueryDescriptor_RoundTrip_PreservesAllFields()
    {
        var descriptor = new QueryDescriptor
        {
            EntityTypeName = "Product",
            Filters =
            [
                new QueryFilter
                {
                    PropertyName = "Price",
                    Operation = QueryFilterOperation.GreaterThan,
                    Value = 100
                }
            ],
            Sorting =
            [
                new SortDescriptor { PropertyName = "Name", Descending = false, IsSecondary = false }
            ],
            Skip = 10,
            Take = 20,
            Includes = ["Category"],
            Mode = QueryExecutionMode.ToList,
            NoCache = true,
            ApplyDistinct = false,
            DistinctByProperty = "Status",
            AggregateProperty = "Price",
            GroupByProperty = "Category"
        };

        var bytes = MemoryPackSerializer.Serialize(descriptor);
        var deserialized = MemoryPackSerializer.Deserialize<QueryDescriptor>(bytes);

        deserialized.Should().NotBeNull();
        deserialized!.EntityTypeName.Should().Be("Product");
        deserialized.Filters.Should().HaveCount(1);
        deserialized.Filters[0].PropertyName.Should().Be("Price");
        deserialized.Filters[0].Operation.Should().Be(QueryFilterOperation.GreaterThan);
        deserialized.Sorting.Should().HaveCount(1);
        deserialized.Sorting[0].PropertyName.Should().Be("Name");
        deserialized.Skip.Should().Be(10);
        deserialized.Take.Should().Be(20);
        deserialized.Includes.Should().Contain("Category");
        deserialized.Mode.Should().Be(QueryExecutionMode.ToList);
        deserialized.NoCache.Should().BeTrue();
        deserialized.DistinctByProperty.Should().Be("Status");
        deserialized.AggregateProperty.Should().Be("Price");
        deserialized.GroupByProperty.Should().Be("Category");
    }

    [Test]
    public void SortDescriptor_RoundTrip_PreservesAllFields()
    {
        var sort = new SortDescriptor
        {
            PropertyName = "Price",
            Descending = true,
            IsSecondary = true
        };

        var bytes = MemoryPackSerializer.Serialize(sort);
        var deserialized = MemoryPackSerializer.Deserialize<SortDescriptor>(bytes);

        deserialized.Should().NotBeNull();
        deserialized!.PropertyName.Should().Be("Price");
        deserialized.Descending.Should().BeTrue();
        deserialized.IsSecondary.Should().BeTrue();
    }

    [Test]
    public void ChangeEntry_RoundTrip_PreservesAllFields()
    {
        var entry = new ChangeEntry
        {
            EntityTypeName = "Product",
            Operation = ChangeOperation.Add,
            SerializedEntity = [1, 2, 3, 4]
        };

        var bytes = MemoryPackSerializer.Serialize(entry);
        var deserialized = MemoryPackSerializer.Deserialize<ChangeEntry>(bytes);

        deserialized.Should().NotBeNull();
        deserialized!.EntityTypeName.Should().Be("Product");
        deserialized.Operation.Should().Be(ChangeOperation.Add);
        deserialized.SerializedEntity.Should().BeEquivalentTo(new byte[] { 1, 2, 3, 4 });
    }

    [Test]
    public void SaveChangesRequest_RoundTrip_PreservesChanges()
    {
        var request = new SaveChangesRequest
        {
            Changes =
            [
                new ChangeEntry
                {
                    EntityTypeName = "Product",
                    Operation = ChangeOperation.Update,
                    SerializedEntity = [10, 20]
                }
            ]
        };

        var bytes = MemoryPackSerializer.Serialize(request);
        var deserialized = MemoryPackSerializer.Deserialize<SaveChangesRequest>(bytes);

        deserialized.Should().NotBeNull();
        deserialized!.Changes.Should().HaveCount(1);
        deserialized.Changes[0].EntityTypeName.Should().Be("Product");
    }

    [Test]
    public void DataContextResult_RoundTrip_PreservesAllFields()
    {
        var result = DataContextResult.Failure("Something went wrong", 500);

        var bytes = MemoryPackSerializer.Serialize(result);
        var deserialized = MemoryPackSerializer.Deserialize<DataContextResult>(bytes);

        deserialized.Should().NotBeNull();
        deserialized!.IsSuccess.Should().BeFalse();
        deserialized.Message.Should().Be("Something went wrong");
        deserialized.StatusCode.Should().Be(500);
    }
}
