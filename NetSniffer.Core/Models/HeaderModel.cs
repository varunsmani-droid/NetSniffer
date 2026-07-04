namespace NetSniffer.Core.Models;

public class HeaderModel
{
    public string Name { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;

    public HeaderModel() { }

    public HeaderModel(string name, string value)
    {
        Name = name;
        Value = value;
    }
}
