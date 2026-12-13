using System.Globalization;
using MacroDeck.Plugin.Protocol.Limits;
using MacroDeck.Sdk.Variables;
using Serilog;

namespace HWiNFODeck;

public sealed class HWiNFOVariableProvider : IVariableProvider
{
    private static readonly string[] TextVariableIds =
    [
        "hwinfo_status",
        "hwinfo_version",
        "hwinfo_cpu_name",
        "hwinfo_gpu_name",
        "macrodeck_version",
        "macrodeck_sdk_version"
    ];

    private static readonly string[] NumericVariableIds =
    [
        "hwinfo_sensor_count",
        "hwinfo_cpu_usage",
        "hwinfo_cpu_temperature",
        "hwinfo_cpu_package_temperature",
        "hwinfo_cpu_clock",
        "hwinfo_cpu_effective_clock",
        "hwinfo_cpu_power",
        "hwinfo_cpu_voltage",
        "hwinfo_cpu_fan_rpm",
        "hwinfo_gpu_usage",
        "hwinfo_gpu_temperature",
        "hwinfo_gpu_hotspot_temperature",
        "hwinfo_gpu_memory_junction_temperature",
        "hwinfo_gpu_memory_usage",
        "hwinfo_gpu_clock",
        "hwinfo_gpu_effective_clock",
        "hwinfo_gpu_power",
        "hwinfo_gpu_fan_rpm",
        "hwinfo_network_download_speed_mbps",
        "hwinfo_network_download_speed_mb_s",
        "hwinfo_network_upload_speed_mbps",
        "hwinfo_network_upload_speed_mb_s",
        "hwinfo_drive_used_percent",
        "hwinfo_drive_free_space_gb"
    ];

    private readonly HWiNFOSharedMemoryService _service;
    private readonly ILogger _logger;
    private readonly VariableDefinition[] _variables;

    public HWiNFOVariableProvider(HWiNFOSharedMemoryService service, ILogger logger)
    {
        _service = service;
        _logger = logger.ForContext<HWiNFOVariableProvider>();
        _logger.Information("[Variables] Registering HWiNFO variables...");
        _variables = RegisterVariables();
        foreach (var definition in _variables)
            _logger.Information("[Variables] Registered: {VariableName}", definition.Name);
        _logger.Information("[Variables] HWiNFO variables registered: {Count}", _variables.Length);
        }

        public IReadOnlyList<VariableDefinition> Variables => _variables;
        public IReadOnlyList<VariableDefinition> DeclaredVariables => _variables;
    public bool VariablesDependOnConfiguration => false;
    public bool SupportsCatalog => true;
    public bool SupportsPush => false;
    public bool SupportsSearch => true;
    public string CatalogName => "HWiNFO";
    public int? CatalogEntryCount => _service.ReadingCount;

    private VariableDefinition[] RegisterVariables()
    {
        try
        {
            var definitions = TextVariableIds
                .Select(id => CreateDefinition(id, VariableType.Text))
                .Concat(NumericVariableIds.Select(id => CreateDefinition(id, VariableType.Numeric)))
                .ToArray();

            return definitions;
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "[Variables] HWiNFO variable registration failed");
            throw;
        }
    }

    private static VariableDefinition CreateDefinition(string id, VariableType type)
    {
        var localId = id.Replace('_', '-');
        var definition = type == VariableType.Numeric
            ? VariableDefinition.Eager(id, type, 2)
            : VariableDefinition.Eager(id, type);

        return definition with
        {
            Id = localId,
            Name = id,
            DisplayName = id,
            Description = "HWiNFO Shared Memory value"
        };
    }

    public ValueTask<VariableReading> ReadAsync(string localId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (TryParseSensorVariableId(localId))
        {
            var sensorReading = _service.FindByVariableId(localId);
            return ValueTask.FromResult(
                sensorReading is null
                    ? VariableReading.Unavailable
                    : VariableReading.Of(sensorReading.Value));
        }

        var variableName = localId.Replace('-', '_');
        if (variableName.Equals("hwinfo_status", StringComparison.OrdinalIgnoreCase))
            return ValueTask.FromResult(VariableReading.Of(_service.Status));
        if (variableName.Equals("hwinfo_version", StringComparison.OrdinalIgnoreCase))
            return ValueTask.FromResult(
                string.IsNullOrWhiteSpace(_service.Version)
                    ? VariableReading.Unavailable
                    : VariableReading.Of(_service.Version));
        if (variableName.Equals("hwinfo_sensor_count", StringComparison.OrdinalIgnoreCase))
            return ValueTask.FromResult(VariableReading.Of(_service.Readings.Count));
        if (variableName.Equals("macrodeck_version", StringComparison.OrdinalIgnoreCase))
            return ValueTask.FromResult(
                MacroDeckHostInfo.MacroDeckVersion is { } hostVersion
                    ? VariableReading.Of(hostVersion)
                    : VariableReading.Unavailable);
        if (variableName.Equals("macrodeck_sdk_version", StringComparison.OrdinalIgnoreCase))
            return ValueTask.FromResult(VariableReading.Of(MacroDeckHostInfo.SdkVersion));

        if (variableName.Equals("hwinfo_cpu_name", StringComparison.OrdinalIgnoreCase))
        {
            var cpuReading = FindReading("CPU");
            return ValueTask.FromResult(
                cpuReading is null
                    ? VariableReading.Unavailable
                    : VariableReading.Of(cpuReading.SensorName));
        }

        if (variableName.Equals("hwinfo_gpu_name", StringComparison.OrdinalIgnoreCase))
        {
            var gpuName = SensorAliases.FindGpuName(_service.Readings);
            return ValueTask.FromResult(
                gpuName is null
                    ? VariableReading.Unavailable
                    : VariableReading.Of(gpuName));
        }

        var reading = variableName switch
        {
            "hwinfo_cpu_usage" => FindReading("CPU Usage", "Total CPU Usage"),
            "hwinfo_cpu_temperature" => FindCpuTemperature(),
            "hwinfo_cpu_package_temperature" => FindCpuPackageTemperature(),
            "hwinfo_cpu_clock" => FindReading("CPU Clock", "Core Clock"),
            "hwinfo_cpu_effective_clock" => FindReading("Effective Clock"),
            "hwinfo_cpu_power" => FindCpuReading(
                SensorAliases.IsPowerUnit,
                "CPU Package Power", "CPU Power", "Package Power"),
            "hwinfo_cpu_voltage" => FindCpuReading(
                SensorAliases.IsVoltageUnit,
                "CPU Core Voltage", "Core Voltage", "CPU Vcore", "Vcore", "VR VCC", "IA Voltage", "Core VID"),
            "hwinfo_cpu_fan_rpm" => FindReading("CPU Fan", "CPU"),
            "hwinfo_gpu_usage" => FindGpuReading(SensorAliases.GpuUsageLabels, SensorAliases.IsPercentUnit),
            "hwinfo_gpu_temperature" => FindGpuReading(
                SensorAliases.GpuTemperatureLabels,
                SensorAliases.IsTemperatureUnit),
            "hwinfo_gpu_hotspot_temperature" => FindGpuReading(
                SensorAliases.GpuHotSpotTemperatureLabels,
                SensorAliases.IsTemperatureUnit),
            "hwinfo_gpu_memory_junction_temperature" => FindGpuReading(
                SensorAliases.GpuMemoryJunctionTemperatureLabels,
                SensorAliases.IsTemperatureUnit),
            "hwinfo_gpu_memory_usage" => FindGpuReading(
                SensorAliases.GpuMemoryUsageLabels,
                SensorAliases.IsPercentUnit),
            "hwinfo_gpu_clock" => FindGpuReading(SensorAliases.GpuClockLabels),
            "hwinfo_gpu_effective_clock" => FindGpuReading(SensorAliases.GpuEffectiveClockLabels),
            "hwinfo_gpu_power" => FindGpuReading(SensorAliases.GpuPowerLabels),
            "hwinfo_gpu_fan_rpm" => FindGpuReading(SensorAliases.GpuFanLabels, SensorAliases.IsRpmUnit),
            "hwinfo_drive_used_percent" => FindDriveReading(
                "used percent",
                SensorAliases.FindDriveUsedPercent,
                fixedDrive => fixedDrive.UsedPercent),
            "hwinfo_drive_free_space_gb" => FindDriveReading(
                "free space",
                SensorAliases.FindDriveFreeGigabytes,
                fixedDrive => fixedDrive.FreeGigabytes),
            _ => null
        };

        if (reading is not null)
            return ValueTask.FromResult(VariableReading.Of(reading.Value));

        if (variableName.StartsWith("hwinfo_network_", StringComparison.OrdinalIgnoreCase))
        {
            var download = variableName.Contains("download", StringComparison.OrdinalIgnoreCase);
            var network = download
                ? SensorAliases.FindDownloadReading(_service.Readings)
                : SensorAliases.FindUploadReading(_service.Readings);
            _logger.Debug(
                "[Variables] Network {Direction} lookup: {Result}",
                download ? "download" : "upload",
                network is null ? "unavailable" : $"{network.SensorName} / {network.ReadingName} = {network.Value} {network.Unit}");
            var value = variableName.EndsWith("mbps", StringComparison.OrdinalIgnoreCase)
                ? NetworkSpeedConverter.ToMegabitsPerSecond(network)
                : NetworkSpeedConverter.ToMegabytesPerSecond(network);
            return ValueTask.FromResult(
                value is null
                    ? VariableReading.Unavailable
                    : VariableReading.Of(value.Value));
        }

        return ValueTask.FromResult(VariableReading.Unavailable);
    }

    private HWiNFOSensor? FindDriveReading(
        string what,
        Func<IReadOnlyList<HWiNFOSensor>, double?> fromHwinfo,
        Func<(double UsedPercent, double FreeGigabytes, string Name), double> fromFixedDrive)
    {
        var value = fromHwinfo(_service.Readings);
        if (value is not null)
            return new HWiNFOSensor(0, "HWiNFO", 0, what, "", value.Value);

        var fixedDrive = SensorAliases.ReadFixedDrive();
        _logger.Debug(
            "[Variables] Drive {What} lookup: {Result}",
            what,
            fixedDrive is null ? "unavailable" : $"fixed drive {fixedDrive.Value.Name}");
        return fixedDrive is null
            ? null
            : new HWiNFOSensor(0, fixedDrive.Value.Name, 0, what, "", fromFixedDrive(fixedDrive.Value));
    }

    private HWiNFOSensor? FindCpuTemperature()
    {
        return FindCpuTemperatureReading(
            "CPU (Tctl/Tdie)",
            "CPU Package (DTS)",
            "CPU Package (Enhanced)",
            "CPU Package",
            "CPU Die (average)",
            "CPU Die");
    }

    private HWiNFOSensor? FindCpuPackageTemperature()
    {
        return FindCpuTemperatureReading(
            "CPU Package (DTS)",
            "CPU Package (Enhanced)",
            "CPU Package",
            "CPU (Tctl/Tdie)",
            "CPU Die (average)",
            "CPU Die");
    }

    private HWiNFOSensor? FindCpuTemperatureReading(params string[] readingNames)
    {
        var reading = FindCpuReading(SensorAliases.IsTemperatureUnit, readingNames);
        _logger.Debug(
            "[Variables] CPU temperature lookup ({ReadingNames}): {Result}",
            string.Join(", ", readingNames),
            reading is null ? "unavailable" : $"{reading.Value} {reading.Unit}");
        return reading;
    }

    private HWiNFOSensor? FindCpuReading(Func<string, bool> unitMatches, params string[] readingNames)
    {
        var readings = _service.Readings;
        foreach (var readingName in readingNames)
        {
            var reading = readings.FirstOrDefault(x =>
                x.SensorName.Contains("CPU", StringComparison.OrdinalIgnoreCase) &&
                unitMatches(x.Unit) &&
                (x.ReadingName.Equals(readingName, StringComparison.OrdinalIgnoreCase) ||
                 x.ReadingName.StartsWith(readingName + " ", StringComparison.OrdinalIgnoreCase)));
            if (reading is not null)
                return reading;
        }

        return null;
    }

    private HWiNFOSensor? FindGpuReading(string[] labels, Func<string, bool>? unitOk = null)
    {
        var reading = SensorAliases.FindGpuReading(_service.Readings, labels, unitOk);
        _logger.Debug(
            "[Variables] GPU lookup ({Labels}): {Result}",
            string.Join(", ", labels),
            reading is null ? "unavailable" : $"{reading.SensorName} / {reading.ReadingName} = {reading.Value} {reading.Unit}");
        return reading;
    }

    private HWiNFOSensor? FindReading(params string[] terms)
    {
        foreach (var term in terms)
        {
            var reading = _service.Find(term);
            if (reading is not null)
                return reading;
        }

        return null;
    }

    public ValueTask<VariableDefinition?> ResolveAsync(
        string localId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var declared = _variables.FirstOrDefault(x =>
            string.Equals(x.Id, localId, StringComparison.OrdinalIgnoreCase));
        if (declared is not null)
            return ValueTask.FromResult<VariableDefinition?>(declared);

        return ValueTask.FromResult<VariableDefinition?>(
            TryParseSensorVariableId(localId)
                ? CreateSensorDefinition(localId, localId, "", "")
                : null);
    }

    public ValueTask<VariableCatalogPage> DiscoverAsync(
        VariableCatalogQuery query,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(query.PageSize);

        var readings = _service.Readings
            .Where(reading =>
                string.IsNullOrWhiteSpace(query.Search) ||
                $"{reading.SensorName} {reading.ReadingName}".Contains(
                    query.Search,
                    StringComparison.OrdinalIgnoreCase))
            .OrderBy(reading => reading.SensorId)
            .ThenBy(reading => reading.ReadingId)
            .ToArray();

        var offset = 0;
        if (!string.IsNullOrEmpty(query.ContinuationToken) &&
            (!int.TryParse(
                query.ContinuationToken,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out offset) ||
             offset < 0))
        {
            throw new ArgumentException("The sensor catalog continuation token is invalid.", nameof(query));
        }

        var items = readings
            .Skip(offset)
            .Take(Math.Min(query.PageSize, ProtocolLimits.MaxVariableCatalogPageSize))
            .Select(reading => CreateSensorDefinition(
                reading.VariableId,
                reading.VariableId,
                reading.SensorName,
                reading.ReadingName,
                reading.Unit))
            .ToArray();
        var nextOffset = offset + items.Length;

        return ValueTask.FromResult(new VariableCatalogPage
        {
            Items = items,
            ContinuationToken = nextOffset < readings.Length
                ? nextOffset.ToString(CultureInfo.InvariantCulture)
                : null
        });
    }

    private static VariableDefinition CreateSensorDefinition(
        string id,
        string name,
        string sensorName,
        string readingName,
        string unit = "") =>
        VariableDefinition.OnDemand(name, VariableType.Numeric) with
        {
            Id = id,
            DisplayName = string.IsNullOrEmpty(sensorName)
                ? id
                : $"{sensorName} / {readingName}",
            Unit = unit
        };

    private static bool TryParseSensorVariableId(string localId)
    {
        if (!localId.StartsWith("sensor_", StringComparison.Ordinal))
            return false;

        var idParts = localId.AsSpan("sensor_".Length);
        var separator = idParts.IndexOf('_');
        return separator > 0 &&
            idParts[(separator + 1)..].IndexOf('_') < 0 &&
            uint.TryParse(idParts[..separator], NumberStyles.None, CultureInfo.InvariantCulture, out var sensorId) &&
            uint.TryParse(idParts[(separator + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var readingId) &&
            sensorId != 0 &&
            readingId != 0;
    }

    public async ValueTask<IReadOnlyList<VariableValue>> SubscribeAsync(
        IReadOnlyCollection<string> localIds,
        CancellationToken cancellationToken)
    {
        var values = await Task.WhenAll(
            localIds.Select(async id => VariableValue.Of(id, await ReadAsync(id, cancellationToken))));
        return values;
    }

    public Task OnAttachedAsync(IVariableSink sink, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public ValueTask<VariableWriteResult> SetValueAsync(
        string localId,
        object? value,
        CancellationToken cancellationToken) =>
        ValueTask.FromResult(VariableWriteResult.NotWritable("HWiNFO sensors are read-only."));
}
