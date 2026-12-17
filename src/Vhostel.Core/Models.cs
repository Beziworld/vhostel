using YamlDotNet.Serialization;

namespace Vhostel.Core;

/** <summary>Signals a problem the user can act on; the message is shown without a stack trace.</summary> */
public class VhostelException : Exception
{
    public VhostelException(string message, Exception? inner = null)
        : base(Tr(message), inner)
    {
    }

    public VhostelException(Message message, Exception? inner = null)
        : base(message.ToString(), inner)
    {
    }
}

/** <summary>Signals a missing Windows package that the program is able to download.</summary> */
public sealed class MissingPackageException(SystemPackage package, string component)
    : VhostelException($"{component} wymaga pakietu {package.Name}. Zainstaluj go w oknie programu albo poleceniem: vhostel packages install {package.Id}")
{
    public SystemPackage Package { get; } = package;
}

/** <summary>Global settings stored in vhostel.yml.</summary> */
public sealed class Settings
{
    public string Address { get; set; } = "127.77.0.1";
    public int HttpPort { get; set; } = 80;
    public int HttpsPort { get; set; } = 443;
    public int FallbackHttpPort { get; set; } = 8080;
    public int FallbackHttpsPort { get; set; } = 8443;

    /** <summary>Additional address of the panel, http://address:port; 0 leaves only its domain.</summary> */
    public int PhpMyAdminPort { get; set; }

    /** <summary>The same for Adminer.</summary> */
    public int AdminerPort { get; set; }
    public int FirstPoolPort { get; set; } = 19000;
    public string Tld { get; set; } = "test";

    /** <summary>pl, en or de; empty follows Windows.</summary> */
    public string Language { get; set; } = "";
    public string Php { get; set; } = "";
    public string Nginx { get; set; } = "";

    /** <summary>Python of sites that do not choose their own; empty means the one from Windows.</summary> */
    public string Python { get; set; } = "";

    /** <summary>Node.js of sites that do not choose their own; empty means the one from Windows.</summary> */
    public string Node { get; set; } = "";

    public int Workers { get; set; } = 4;

    /** <summary>Minutes without requests after which PHP frees its memory; 0 keeps it running permanently.</summary> */
    public int PhpIdleMinutes { get; set; } = 10;

    public bool WebAutostart { get; set; } = true;

    /** <summary>Whether the window asks vendors once a day for newer versions.</summary> */
    [YamlMember(DefaultValuesHandling = DefaultValuesHandling.Preserve)]
    public bool UpdateCheck { get; set; } = true;

    /** <summary>What an AI agent connected through MCP may do: off, read, manage or full.</summary> */
    public string Mcp { get; set; } = "off";

    public List<string> Extensions { get; set; } = [];
}

/** <summary>A supervised server such as a database, stored in services/{name}.yml.</summary> */
public sealed class ServiceConfig
{
    /** <summary>File name without the extension; identifies the service and its data directory.</summary> */
    [YamlIgnore]
    public string Name { get; set; } = "";

    public string Component { get; set; } = "";
    public string Version { get; set; } = "";
    public string Address { get; set; } = "";
    public int Port { get; set; }
    public int WebPort { get; set; }

    [YamlMember(DefaultValuesHandling = DefaultValuesHandling.Preserve)]
    public bool Autostart { get; set; } = true;

    /** <summary>Password of the administrative account, used by phpMyAdmin only.</summary> */
    public string Password { get; set; } = "";
    public string Args { get; set; } = "";
    public string Config { get; set; } = "";
}

/** <summary>A single virtual host stored in sites/{domain}.yml.</summary> */
public sealed class SiteConfig
{
    public string Domain { get; set; } = "";
    public List<string> Aliases { get; set; } = [];
    public string Path { get; set; } = "";
    public string Docroot { get; set; } = "";
    public string Profile { get; set; } = "";
    public string Php { get; set; } = "";

    /** <summary>Whether services and background processes of this site start together with Vhostel.</summary> */
    [YamlMember(DefaultValuesHandling = DefaultValuesHandling.Preserve)]
    public bool Autostart { get; set; } = true;

    /** <summary>nginx when empty; see <see cref="ApacheConfig"/> for the variants with Apache.</summary> */
    public string Server { get; set; } = "";

    [YamlIgnore]
    public bool UsesApache => UsesPhp && Server is (ApacheConfig.Server or ApacheConfig.Hybrid);

    /** <summary>Starts a server brought by the project, for example "npm run dev"; nginx forwards all requests to it.</summary> */
    public string Command { get; set; } = "";

    /** <summary>Port of that server; zero lets Vhostel choose one and pass it in the PORT variable.</summary> */
    public int Port { get; set; }

    [YamlIgnore]
    public bool UsesCommand => Command != "";

    /** <summary>Address of a server that already runs, for example in a container; such a site has no directory and no PHP.</summary> */
    public string Proxy { get; set; } = "";

    [YamlIgnore]
    public bool UsesProxy => Proxy != "";

    [YamlIgnore]
    public bool UsesPhp => !UsesCommand && !UsesProxy;

    [YamlMember(DefaultValuesHandling = DefaultValuesHandling.Preserve)]
    public bool Https { get; set; } = true;

    [YamlMember(DefaultValuesHandling = DefaultValuesHandling.Preserve)]
    public bool Enabled { get; set; } = true;

    /** <summary>Limits PHP of this site to its own directory, temporary files and sessions.</summary> */
    [YamlMember(DefaultValuesHandling = DefaultValuesHandling.Preserve)]
    public bool Isolate { get; set; } = true;

    /** <summary>Additional files and directories that an isolated site may use.</summary> */
    public List<string> Allow { get; set; } = [];

    /** <summary>Service and database assigned to this site. They decide what the user interface opens and which services start with Vhostel.</summary> */
    public string DatabaseServer { get; set; } = "";
    public string Database { get; set; } = "";
    public string RedisServer { get; set; } = "";
    public int RedisDatabase { get; set; }

    /** <summary>Debugger of this site; other sites keep full speed.</summary> */
    public bool Xdebug { get; set; }

    /** <summary>Node.js line or version for the terminal and the background processes, or "system" for the one from Windows; empty follows the project and the default.</summary> */
    public string Node { get; set; } = "";

    /** <summary>Python version in the same form as <see cref="Node"/>; a virtual environment of the project takes precedence.</summary> */
    public string Python { get; set; } = "";

    public int Workers { get; set; }
    public List<string> Extensions { get; set; } = [];
    public Dictionary<string, string> Env { get; set; } = [];
    public string Ini { get; set; } = "";
    public string Nginx { get; set; } = "";
    public string Apache { get; set; } = "";
    public Dictionary<string, ProcessConfig> Processes { get; set; } = [];

    [YamlIgnore]
    public IEnumerable<string> Names => Aliases.Prepend(Domain);
}

/** <summary>A supervised background process declared by a site.</summary> */
public sealed class ProcessConfig
{
    public string Command { get; set; } = "";
    public string Directory { get; set; } = "";
    public int Copies { get; set; } = 1;
    public bool Autostart { get; set; } = true;
    public RestartPolicy Restart { get; set; } = RestartPolicy.Always;
    public Dictionary<string, string> Env { get; set; } = [];
}

public enum RestartPolicy { Always, OnFailure, Never }

/** <summary>Initial settings for a family of applications.</summary> */
public sealed class Profile
{
    public string Id { get; set; } = "";
    public int Priority { get; set; } = 100;
    public List<string> Detect { get; set; } = [];
    public string Docroot { get; set; } = "";
    public bool FrontController { get; set; }

    /** <summary>Last argument of try_files; empty selects index.php for applications with a front controller.</summary> */
    public string Fallback { get; set; } = "";

    /** <summary>Excludes the profile from detection, so that it is only used when chosen.</summary> */
    public bool Manual { get; set; }
    public string Nginx { get; set; } = "";
}

/** <summary>Describes where a component comes from and how its version is recognised.</summary> */
public sealed class Recipe
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /** <summary>Release lines accepted by the recipe; an empty list accepts every version.</summary> */
    public List<string> Supported { get; set; } = [];

    /** <summary>Sources in order of preference; earlier entries win when a version repeats.</summary> */
    public List<RecipeSource> Sources { get; set; } = [];
    public RecipeDetect Detect { get; set; } = new();

    /** <summary>Number of version parts naming a release line, e.g. 2 for PHP 8.5 and 1 for PostgreSQL 17.</summary> */
    public int LineParts { get; set; } = 2;
    public string Description { get; set; } = "";

    /** <summary>Terms the user accepts by downloading; shown before the download when present.</summary> */
    public string Notice { get; set; } = "";
    public List<RecipeRequirement> Requires { get; set; } = [];

    /** <summary>Present when the component runs as a supervised server.</summary> */
    public RecipeService? Service { get; set; }

    public string Line(string version) => string.Join('.', version.Split('.').Take(LineParts));

    /** <summary>True for recipes shipped with the program, which refer to official vendors only.</summary> */
    [YamlIgnore]
    public bool BuiltIn { get; set; }
}

public sealed class RecipeSource
{
    public string Type { get; set; } = "";
    public string Url { get; set; } = "";
    public string Variant { get; set; } = "";
    public string Pattern { get; set; } = "";
    public string Download { get; set; } = "";

    /** <summary>Address of a file whose first word is the SHA-256 checksum of the download.</summary> */
    public string Checksum { get; set; } = "";
}

/** <summary>A Windows package required by the listed release lines; an empty list means all of them.</summary> */
public sealed class RecipeRequirement
{
    public string Package { get; set; } = "";
    public List<string> Lines { get; set; } = [];
}

/** <summary>Describes how a server is initialised, configured and started. Texts accept {{placeholders}}.</summary> */
public sealed class RecipeService
{
    public string Scheme { get; set; } = "";
    public int Port { get; set; }
    public int WebPort { get; set; }

    /** <summary>Keeps separate data for every release line, because their formats are incompatible.</summary> */
    public bool PerLine { get; set; }
    public RecipeCommand? Init { get; set; }
    public RecipeCommand Run { get; set; } = new();
    public string ConfigFile { get; set; } = "";
    public string Config { get; set; } = "";
}

public sealed class RecipeCommand
{
    public string File { get; set; } = "";
    public string Args { get; set; } = "";

    /** <summary>Path below the data directory whose presence shows that the command already succeeded.</summary> */
    public string Creates { get; set; } = "";
}

public sealed class RecipeDetect
{
    public string File { get; set; } = "";
    /** <summary>Arguments printing the version; without them the pattern is applied to the file content.</summary> */
    public List<string> Args { get; set; } = [];
    public string Pattern { get; set; } = "";
}

/** <summary>An application that the program can install as a new site, stored in apps/{id}.yml.</summary> */
public sealed class AppRecipe
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /** <summary>Group in the catalogue: cms, shop, forum, wiki, tool or framework.</summary> */
    public string Category { get; set; } = "";
    public string Description { get; set; } = "";
    public string Homepage { get; set; } = "";

    /** <summary>Lowest supported PHP line.</summary> */
    public string Php { get; set; } = "";

    /** <summary>mysql when required, optional when the application works without it, otherwise empty.</summary> */
    public string Database { get; set; } = "";
    public string Docroot { get; set; } = "";
    public string Profile { get; set; } = "";

    /** <summary>Composer package; replaces Sources.</summary> */
    public string Package { get; set; } = "";
    public List<RecipeSource> Sources { get; set; } = [];

    /** <summary>Archive inside the downloaded one that contains the application.</summary> */
    public string Inner { get; set; } = "";

    /** <summary>Directory of the archive that contains the application.</summary> */
    public string Root { get; set; } = "";
    public List<AppFile> Files { get; set; } = [];

    /** <summary>Arguments of a PHP command that prepares a newly connected database.</summary> */
    public List<string> Migrate { get; set; } = [];

    public Recipe AsRecipe() => new() { Id = Id, Name = Name, Sources = Sources };
}

/** <summary>A configuration file created from an example; an empty From creates an empty file. Values accept {{placeholders}}.</summary> */
public sealed class AppFile
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";

    /** <summary>Skips the file when the application is installed without a database.</summary> */
    public bool Database { get; set; }
    public Dictionary<string, string> Replace { get; set; } = [];
    public Dictionary<string, string> Env { get; set; } = [];
}

/** <summary>Manifest of an installed or linked component version.</summary> */
public sealed class RuntimeManifest
{
    public string Id { get; set; } = "";
    public string Version { get; set; } = "";
    public string Path { get; set; } = "";
    public string Origin { get; set; } = "";
    public string Sha256 { get; set; } = "";
}

/** <summary>An available component version; Directory points at the actual binaries.</summary> */
public sealed record Runtime(string Id, string Version, string Directory, string Origin, string StoreDirectory)
{
    public bool IsLinked => !string.Equals(Directory, StoreDirectory, StringComparison.OrdinalIgnoreCase);
}
