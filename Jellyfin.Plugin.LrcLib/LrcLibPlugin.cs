using System;
using System.Collections.Generic;
using Jellyfin.Plugin.HLrcLib.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.HLrcLib;

/// <summary>
/// LrcLib plugin.
/// </summary>
public class LrcLibPlugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>
    /// The name of the HTTP client <see cref="PluginServiceRegistrator"/> registers with the
    /// plugin's user agent, and that every lrclib.net request is sent with.
    /// </summary>
    public const string HttpClientName = "LrcLib";

    /// <summary>
    /// Initializes a new instance of the <see cref="LrcLibPlugin"/> class.
    /// </summary>
    /// <param name="applicationPaths">Instance of the <see cref="IApplicationPaths"/>.</param>
    /// <param name="xmlSerializer">Instance of the <see cref="IXmlSerializer"/>.</param>
    public LrcLibPlugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <inheritdoc />
    public override string Name => "HLrcLib Lyrics";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse("0DE20B0F-A209-4A8D-A9F8-80CE875C0B85");

    /// <summary>
    /// Gets the current plugin instance.
    /// </summary>
    public static LrcLibPlugin? Instance { get; private set; }

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = Name,
            EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.config.html"
        };
    }
}
