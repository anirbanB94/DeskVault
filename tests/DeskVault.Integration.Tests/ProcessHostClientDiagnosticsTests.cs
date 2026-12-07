using DeskVault.Tests.ProcessHosting;
using Xunit;

namespace DeskVault.Integration.Tests;

public sealed class ProcessHostClientDiagnosticsTests
{
    [Fact]
    public void Append_WhenInputExceedsCapacity_RetainsOnlyMaximumAndMarksTruncated()
    {
        // Arrange
        var buffer = new BoundedDiagnosticBuffer(maximumCharacters: 8);

        // Act
        buffer.Append("123456789");
        (string content, bool wasTruncated) = buffer.GetSnapshot();

        // Assert
        Assert.Equal("12345678", content);
        Assert.True(wasTruncated);
    }

    [Fact]
    public void Append_WhenCapacityIsReachedAcrossCalls_DoesNotGrowRetainedContent()
    {
        // Arrange
        var buffer = new BoundedDiagnosticBuffer(maximumCharacters: 8);

        // Act
        buffer.Append("1234");
        buffer.Append("5678");
        buffer.Append("additional output");

        (string content, bool wasTruncated) = buffer.GetSnapshot();

        // Assert
        Assert.Equal("12345678", content);
        Assert.True(wasTruncated);
    }

    [Fact]
    public void Append_WhenContentFits_RetainsAllContentWithoutTruncation()
    {
        // Arrange
        var buffer = new BoundedDiagnosticBuffer(maximumCharacters: 16);

        // Act
        buffer.Append("standard ");
        buffer.Append("output");

        (string content, bool wasTruncated) = buffer.GetSnapshot();

        // Assert
        Assert.Equal("standard output", content);
        Assert.False(wasTruncated);
    }
}