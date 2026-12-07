using SupOCR.Domain;
using SupOCR.Pgs;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// A cropped composition object places part of an object inside a window. None of the nine
/// sample films contains one, so this branch had never been exercised: the corpus cannot
/// catch a mistake here, only a constructed case can.
/// </summary>
public class CroppedObjectTests
{
    [Fact]
    public void ACroppedObjectIsOffsetFromItsWindow()
    {
        // Window at 600,800; the object shows a 100x50 slice starting 20,10 inside it.
        var window = new Rect(600, 800, 400, 200);
        var cropped = new CompositionObject(0, 0, Cropped: true, new Rect(20, 10, 100, 50));

        Assert.Equal(620, CompositionObject.OriginX(cropped, window));
        Assert.Equal(810, CompositionObject.OriginY(cropped, window));
    }

    [Fact]
    public void AnUncroppedObjectSitsAtItsWindowOrigin()
    {
        var window = new Rect(600, 800, 400, 200);
        var plain = new CompositionObject(0, 0, Cropped: false, new Rect(0, 0, 0, 0));

        Assert.Equal(600, CompositionObject.OriginX(plain, window));
        Assert.Equal(800, CompositionObject.OriginY(plain, window));
    }

    [Fact]
    public void ACropAtTheWindowOriginIsUnchanged()
    {
        // The case every sample file produces: crop offset zero, so the two rules agree and a
        // wrong rule would go unnoticed.
        var window = new Rect(712, 889, 479, 34);
        var cropped = new CompositionObject(0, 0, Cropped: true, new Rect(0, 0, 479, 34));

        Assert.Equal(712, CompositionObject.OriginX(cropped, window));
        Assert.Equal(889, CompositionObject.OriginY(cropped, window));
    }
}
