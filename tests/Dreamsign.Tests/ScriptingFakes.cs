namespace Autodesk.Fake
{
    /// <summary>Stands in for a Revit API object: reflecting it would throw or recurse.</summary>
    public sealed class FakeElement
    {
        public FakeElement Self => this;
        public string Secret => throw new InvalidOperationException("Autodesk objects must not be reflected");
        public override string ToString() => "FakeElement#7";
    }
}

namespace Dreamsign.Tests.Fakes
{
    public static class Dangerous
    {
        public static int Boom() => 1;
        public static int Fine() => 2;
    }

    public sealed class Holder
    {
        public string Name { get; init; } = "holder";
        public Autodesk.Fake.FakeElement Element { get; init; } = new();
        public object Boxed { get; init; } = new Autodesk.Fake.FakeElement();
    }
}
