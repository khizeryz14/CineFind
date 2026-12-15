using CineFind.Core.Search;
using Xunit;

namespace CineFind.Tests;

public class TasteVectorTests
{
    [Fact]
    public void SingleSeed_IsItsNormalisedSelf()
    {
        var c = TasteVector.Centroid([[3f, 4f]])!;
        Assert.Equal(0.6f, c[0], 5);
        Assert.Equal(0.8f, c[1], 5);
    }

    [Fact]
    public void LargeNormSeed_DoesNotDominate()
    {
        var c = TasteVector.Centroid([[100f, 0f], [0f, 1f]])!;
        Assert.Equal(c[0], c[1], 5);
    }

    [Fact]
    public void Result_IsUnitLength()
    {
        var c = TasteVector.Centroid([[1f, 2f, 3f], [-2f, 1f, 0.5f], [0.3f, 0.3f, 4f]])!;
        Assert.Equal(1.0, Math.Sqrt(c.Sum(x => (double)x * x)), 5);
    }

    [Fact]
    public void OppositeSeeds_ReturnNull() =>
        Assert.Null(TasteVector.Centroid([[1f, 0f], [-1f, 0f]]));

    [Fact]
    public void Empty_ReturnsNull() =>
        Assert.Null(TasteVector.Centroid([]));

    [Fact]
    public void Cosine_Basics()
    {
        Assert.Equal(1.0, TasteVector.Cosine([1f, 2f], [2f, 4f]), 6);
        Assert.Equal(0.0, TasteVector.Cosine([1f, 0f], [0f, 1f]), 6);
        Assert.Equal(0.0, TasteVector.Cosine([0f, 0f], [1f, 1f]), 6);
    }
}
