using System.Collections.Generic;
using NUnit.Framework;
using RelayFormation.Core;

namespace RelayFormation.Tests
{
    public class MoonBandTests
    {
        // Kerbin of the pack: the Mun at 90 960 km with a sphere of 13 860 km, Minmus far above
        static readonly BodyInput Kerbin = new BodyInput
        {
            Moons = new List<MoonBand>
            {
                new MoonBand { Name = "Mun", Low = 77.1e6, High = 104.82e6 },
                new MoonBand { Name = "Minmus", Low = 200e6, High = 260e6 },
            },
        };

        [TestCase(70e6, 70e6, null)]
        [TestCase(85e6, 85e6, "Mun")]
        [TestCase(111.6e6, 111.6e6, null)]
        [TestCase(100e6, 111.6e6, "Mun")]    // a phasing orbit that dips into the band
        [TestCase(105e6, 199e6, null)]
        [TestCase(60e6, 300e6, "Mun")]       // through both: the lower is named
        [TestCase(210e6, 210e6, "Minmus")]
        public void The_moon_an_orbit_meets(double low, double high, string moon) =>
            Assert.That(Kerbin.MoonAt(low, high)?.Name, Is.EqualTo(moon));
    }
}
