namespace Cnet.Routing;

[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class BotCommandAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}
