using System.Text.RegularExpressions;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Deploy;

/// <summary>
/// SP-37: sin rotación, el log json-file de Docker crece sin tope hasta llenar el disco del servidor. La
/// rotación va en un ancla común del compose y cada servicio la usa, así ninguno queda fuera.
/// </summary>
public sealed class ComposeLogRotationWiringTests
{
    [Fact]
    public void The_compose_defines_a_rotating_json_file_logging_anchor()
    {
        var compose = ReadCompose().Replace("\r\n", "\n");
        var anchor = Regex.Match(
            compose,
            @"^x-logging: &default-logging\n(?<body>(?:  .*\n)+)",
            RegexOptions.Multiline
        );

        Assert.True(anchor.Success, "Falta el ancla `x-logging: &default-logging` en el compose.");
        var body = anchor.Groups["body"].Value;
        Assert.Matches(@"(?m)^  driver: json-file$", body);
        Assert.Matches(@"(?m)^    max-size: ""\d+m""$", body);
        Assert.Matches(@"(?m)^    max-file: ""\d+""$", body);
    }

    [Fact]
    public void Every_service_rotates_its_logs()
    {
        var offenders = Services(ReadCompose())
            .Where(service => !Regex.IsMatch(service.Block, @"(?m)^    logging: \*default-logging$"))
            .Select(service => service.Name)
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "Estos servicios no rotan sus logs (falta `logging: *default-logging`): " + string.Join(", ", offenders)
        );
    }

    private static List<(string Name, string Block)> Services(string compose)
    {
        var lines = compose.Replace("\r\n", "\n").Split('\n');
        var start = Array.FindIndex(lines, line => line == "services:");
        var services = new List<(string, List<string>)>();
        for (var i = start + 1; i < lines.Length; i++)
        {
            // Fin de la sección services: la siguiente clave de primer nivel.
            if (Regex.IsMatch(lines[i], @"^[a-z]"))
                break;
            var service = Regex.Match(lines[i], @"^  (?<name>[a-z0-9-]+):\s*$");
            if (service.Success)
                services.Add((service.Groups["name"].Value, []));
            else if (services.Count > 0)
                services[^1].Item2.Add(lines[i]);
        }
        return services.Select(s => (s.Item1, string.Join('\n', s.Item2))).ToList();
    }

    private static string ReadCompose()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "deploy", "docker", "docker-compose.yml");
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            directory = directory.Parent;
        }
        throw new FileNotFoundException("deploy/docker/docker-compose.yml");
    }
}
