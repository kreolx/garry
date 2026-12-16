using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.Repositories;
using StackExchange.Redis;

namespace Hogsmeade.Server.Modules.Auth;

public sealed class RedisXmlRepository(IConnectionMultiplexer connectionMultiplexer, string key) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        var entries = connectionMultiplexer.GetDatabase().HashGetAll(key);
        if (entries.Length == 0)
        {
            return Array.Empty<XElement>();
        }

        var elements = new List<XElement>(entries.Length);
        foreach (var entry in entries)
        {
            if (entry.Value.IsNullOrEmpty)
            {
                continue;
            }

            try
            {
                elements.Add(XElement.Parse(entry.Value.ToString()));
            }
            catch (XmlException)
            {
                // Ignore corrupted entries so a single bad value does not prevent startup.
            }
        }

        return elements;
    }

    public void StoreElement(XElement element, string? friendlyName)
    {
        ArgumentNullException.ThrowIfNull(element);

        var field = string.IsNullOrWhiteSpace(friendlyName)
            ? Guid.NewGuid().ToString("N")
            : friendlyName;
        var value = element.ToString(SaveOptions.DisableFormatting);

        connectionMultiplexer.GetDatabase().HashSet(key, field, value);
    }
}
