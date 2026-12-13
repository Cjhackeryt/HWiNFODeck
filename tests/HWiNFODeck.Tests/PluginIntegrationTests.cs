using MacroDeck.Plugin.Testing;
using MacroDeck.Sdk.ConfigFlow;
using MacroDeck.Sdk.Variables;
using NUnit.Framework;
using Serilog;

namespace HWiNFODeck.Tests;

/// <summary>
/// Behaviour tests through <see cref="PluginTestHarness"/>: the plugin's own capability handlers run,
/// but nothing crosses a socket. This is where you test what your integration does.
/// </summary>
[TestFixture]
public sealed class PluginIntegrationTests
{
	private static PluginTestHarness CreateHarness() =>
		PluginTestHarness.Create(builder => builder
			.UseLocalization(Strings.LocalizationCatalog)
			.RegisterIntegration<PluginIntegration>());

	[Test]
	public async Task The_plugin_builds_and_initializes()
	{
		await using var harness = CreateHarness();

		Assert.DoesNotThrowAsync(harness.InitializeIntegrationsAsync);
	}

}

/// <summary>
/// The localization set is generated from <c>Localization/*.resx</c>, so these guard the wiring rather
/// than any wording: a missing catalog registration leaves every label showing its raw key.
/// </summary>
[TestFixture]
public sealed class LocalizationTests
{
	[Test]
	public void The_catalog_is_scoped_to_the_plugin_id()
	{
		Assert.That(Strings.LocalizationCatalog.Scope, Is.EqualTo("plugin:com.cjhackeryt.hwinfodeck"));
	}

	[Test]
	public void English_is_the_default_culture()
	{
		Assert.That(Strings.LocalizationCatalog.DefaultCulture, Is.EqualTo("en"));
		Assert.That(Strings.LocalizationCatalog.Cultures, Does.Contain("en"));
	}

	[Test]
	public void The_plugin_strings_come_from_the_catalog()
	{
		Assert.That(Strings.LocalizationCatalog.KeysOf("en"), Does.Contain("HWiNFO.Description"));
	}

	[Test]
	public void Every_key_the_default_culture_declares_resolves_to_text()
	{
		foreach (var key in Strings.LocalizationCatalog.KeysOf("en"))
		{
			Assert.That(Strings.LocalizationCatalog.TryGetTemplate("en", key, out var text), Is.True);
			Assert.That(text, Is.Not.Empty);
		}
	}
}

/// <summary>
/// The variable provider's fixed catalog: the ids are part of the plugin's public surface
/// (user data binds to them), so a rename or removal must fail a test.
/// </summary>
[TestFixture]
public sealed class VariableProviderTests
{
	private static readonly string[] PluginVersionVariables = ["macrodeck-version", "macrodeck-sdk-version"];

	private static readonly string[] NetworkAndDriveVariables =
	[
		"hwinfo-network-download-speed-mbps",
		"hwinfo-network-download-speed-mb-s",
		"hwinfo-network-upload-speed-mbps",
		"hwinfo-network-upload-speed-mb-s",
		"hwinfo-drive-used-percent",
		"hwinfo-drive-free-space-gb"
	];

	private static readonly string[] GpuVariables =
	[
		"hwinfo-gpu-name",
		"hwinfo-gpu-usage",
		"hwinfo-gpu-temperature",
		"hwinfo-gpu-hotspot-temperature",
		"hwinfo-gpu-memory-junction-temperature",
		"hwinfo-gpu-memory-usage",
		"hwinfo-gpu-clock",
		"hwinfo-gpu-effective-clock",
		"hwinfo-gpu-power",
		"hwinfo-gpu-fan-rpm"
	];

	private static HWiNFOVariableProvider CreateProvider() =>
		new(new HWiNFOSharedMemoryService(new LoggerConfiguration().CreateLogger()),
			new LoggerConfiguration().CreateLogger());

	private static HWiNFOSensor Reading(
		string sensor,
		string name,
		string unit,
		double value,
		uint sensorId,
		uint readingId) =>
		new(sensorId, sensor, readingId, name, unit, value);

	[Test]
	public void The_catalog_declares_the_plugin_version_variables()
	{
		Assert.That(
			CreateProvider().Variables.Select(v => v.Id),
			Is.SupersetOf(PluginVersionVariables));
	}

	[Test]
	public void The_catalog_declares_the_network_and_drive_variables()
	{
		Assert.That(
			CreateProvider().Variables.Select(v => v.Id),
			Is.SupersetOf(NetworkAndDriveVariables));
	}

	[Test]
	public void The_catalog_declares_the_gpu_variables()
	{
		Assert.That(
			CreateProvider().Variables.Select(v => v.Id),
			Is.SupersetOf(GpuVariables));
	}

	[Test]
	public async Task The_sensor_catalog_exposes_readings_from_each_gpu()
	{
		var logger = new LoggerConfiguration().CreateLogger();
		var service = new HWiNFOSharedMemoryService(logger);
		service.ReplaceReadings(
		[
			Reading("[dGPU #0]: AMD Radeon RX 6600", "GPU Temperature", "°C", 55, 10, 1),
			Reading("[GPU #1]: NVIDIA GeForce RTX 5070 Ti", "GPU Temperature", "°C", 42, 11, 1)
		]);
		var provider = new HWiNFOVariableProvider(service, logger);

		var catalog = await provider.DiscoverAsync(
			new VariableCatalogQuery { PageSize = 10 },
			CancellationToken.None);
		var firstGpu = await provider.ReadAsync("sensor_10_1", CancellationToken.None);
		var secondGpu = await provider.ReadAsync("sensor_11_1", CancellationToken.None);

		Assert.That(catalog.Items.Select(item => item.Id), Is.EquivalentTo(["sensor_10_1", "sensor_11_1"]));
		Assert.That(catalog.Items.Select(item => item.DisplayName.ToString()), Is.EquivalentTo(
			[
				"[dGPU #0]: AMD Radeon RX 6600 / GPU Temperature",
				"[GPU #1]: NVIDIA GeForce RTX 5070 Ti / GPU Temperature"
			]));
		Assert.That(firstGpu.Value, Is.EqualTo(55));
		Assert.That(secondGpu.Value, Is.EqualTo(42));
	}

	[Test]
	public async Task The_sensor_catalog_paginates_and_searches_sensor_readings()
	{
		var logger = new LoggerConfiguration().CreateLogger();
		var service = new HWiNFOSharedMemoryService(logger);
		service.ReplaceReadings(
		[
			Reading("[dGPU #0]: AMD Radeon RX 6600", "GPU Temperature", "°C", 55, 10, 1),
			Reading("[GPU #1]: NVIDIA GeForce RTX 5070 Ti", "GPU Temperature", "°C", 42, 11, 1)
		]);
		var provider = new HWiNFOVariableProvider(service, logger);

		var firstPage = await provider.DiscoverAsync(
			new VariableCatalogQuery { PageSize = 1 },
			CancellationToken.None);
		var secondPage = await provider.DiscoverAsync(
			new VariableCatalogQuery { PageSize = 1, ContinuationToken = firstPage.ContinuationToken },
			CancellationToken.None);
		var searchPage = await provider.DiscoverAsync(
			new VariableCatalogQuery { PageSize = 10, Search = "Radeon" },
			CancellationToken.None);

		Assert.That(firstPage.Items.Single().Id, Is.EqualTo("sensor_10_1"));
		Assert.That(firstPage.ContinuationToken, Is.EqualTo("1"));
		Assert.That(secondPage.Items.Single().Id, Is.EqualTo("sensor_11_1"));
		Assert.That(secondPage.ContinuationToken, Is.Null);
		Assert.That(searchPage.Items.Select(item => item.Id), Is.EqualTo(["sensor_10_1"]));
	}

	[Test]
	public async Task Intel_cpu_aliases_match_package_temperature_power_and_vr_vcc_voltage()
	{
		var logger = new LoggerConfiguration().CreateLogger();
		var service = new HWiNFOSharedMemoryService(logger);
		service.ReplaceReadings(
		[
			Reading("CPU [#0]: Intel Core i9-9900K", "CPU Package (DTS)", "°C", 78, 20, 1),
			Reading("CPU [#0]: Intel Core i9-9900K", "Package Power", "W", 95, 20, 2),
			Reading("CPU Enhanced", "VR VCC", "V", 1.18, 21, 3),
			Reading("CPU Enhanced", "VR VCC Temperature (SVID)", "°C", 64, 21, 4)
		]);
		var provider = new HWiNFOVariableProvider(service, logger);

		var temperature = await provider.ReadAsync("hwinfo_cpu_temperature", CancellationToken.None);
		var packageTemperature = await provider.ReadAsync("hwinfo_cpu_package_temperature", CancellationToken.None);
		var power = await provider.ReadAsync("hwinfo_cpu_power", CancellationToken.None);
		var voltage = await provider.ReadAsync("hwinfo_cpu_voltage", CancellationToken.None);
		var sensors = await provider.DiscoverAsync(
			new VariableCatalogQuery { PageSize = 10, Search = "VR VCC Temperature" },
			CancellationToken.None);
		var vrVccTemperature = await provider.ReadAsync("sensor_21_4", CancellationToken.None);

		Assert.Multiple(() =>
		{
			Assert.That(temperature.Value, Is.EqualTo(78));
			Assert.That(packageTemperature.Value, Is.EqualTo(78));
			Assert.That(power.Value, Is.EqualTo(95));
			Assert.That(voltage.Value, Is.EqualTo(1.18));
			Assert.That(sensors.Items.Select(item => item.Id), Is.EqualTo(["sensor_21_4"]));
			Assert.That(vrVccTemperature.Value, Is.EqualTo(64));
		});
	}

	[Test]
	public void The_sensor_catalog_changes_only_when_reading_identity_or_metadata_changes()
	{
		var service = new HWiNFOSharedMemoryService(new LoggerConfiguration().CreateLogger());
		var notifications = 0;
		service.CatalogChanged += () => notifications++;
		var reading = Reading("[dGPU #0]: AMD Radeon RX 6600", "GPU Temperature", "°C", 55, 10, 1);

		Assert.That(service.ReplaceReadings([reading]), Is.True);
		Assert.That(service.ReplaceReadings([reading with { Value = 56 }]), Is.False);
		Assert.That(
			service.ReplaceReadings([reading, Reading("[GPU #1]: NVIDIA GeForce RTX 5070 Ti", "GPU Temperature", "°C", 42, 11, 1)]),
			Is.True);
		Assert.That(service.ReplaceReadings([]), Is.True);
		Assert.That(notifications, Is.EqualTo(3));
	}

	[Test]
	public async Task Sensor_catalog_ids_resolve_when_a_reading_is_temporarily_missing()
	{
		var logger = new LoggerConfiguration().CreateLogger();
		var service = new HWiNFOSharedMemoryService(logger);
		var provider = new HWiNFOVariableProvider(service, logger);

		var definition = await provider.ResolveAsync("sensor_10_1", CancellationToken.None);
		var value = await provider.ReadAsync("sensor_10_1", CancellationToken.None);

		Assert.That(definition, Is.Not.Null);
		Assert.That(value.Value, Is.Null);
	}

	[Test]
	public async Task The_sdk_version_variable_reports_the_built_sdk_version()
	{
		var provider = CreateProvider();

		var reading = await provider.ReadAsync("macrodeck-sdk-version", CancellationToken.None);

		Assert.That(reading.Value is null, Is.False);
		Assert.That(reading.Value, Is.EqualTo(MacroDeckHostInfo.SdkVersion));
		Assert.That(reading.Value!.ToString(), Does.StartWith("3.1.2"));
	}
}

[TestFixture]
public sealed class NetworkSpeedConverterTests
{
	[TestCase(1024.0, "KB/s", 1.0, 8.0)]
	[TestCase(512.0, "kB/s", 0.5, 4.0)]
	[TestCase(2000.0, "MB/s", 2000.0, 16000.0)]
	[TestCase(2.0, "GB/s", 2048.0, 16384.0)]
	[TestCase(1000.0, "Mbps", 125.0, 1000.0)]
	[TestCase(0.0, "B/s", 0.0, 0.0)]
	public void Speed_readings_convert_to_both_rate_units(double value, string unit, double mbPerSecond, double mbps)
	{
		var reading = new HWiNFOSensor(1, "Test NIC", 1, "Download Speed", unit, value);

		Assert.That(NetworkSpeedConverter.ToMegabytesPerSecond(reading), Is.EqualTo(mbPerSecond).Within(0.001));
		Assert.That(NetworkSpeedConverter.ToMegabitsPerSecond(reading), Is.EqualTo(mbps).Within(0.001));
	}

	[Test]
	public void Unsupported_units_are_treated_as_unavailable()
	{
		var reading = new HWiNFOSensor(1, "Test NIC", 1, "Download Speed", "%", 50);

		Assert.That(NetworkSpeedConverter.ToMegabytesPerSecond(reading), Is.Null);
		Assert.That(NetworkSpeedConverter.ToMegabitsPerSecond(reading), Is.Null);
	}

	[Test]
	public void Missing_readings_are_treated_as_unavailable()
	{
		Assert.That(NetworkSpeedConverter.ToMegabytesPerSecond(null), Is.Null);
		Assert.That(NetworkSpeedConverter.ToMegabitsPerSecond(null), Is.Null);
	}
}

[TestFixture]
public sealed class SensorAliasesTests
{
	private static HWiNFOSensor Reading(
		string sensor,
		string name,
		string unit,
		double value,
		uint sensorId = 1,
		uint readingId = 1) =>
		new(sensorId, sensor, readingId, name, unit, value);

	[Test]
	public void Dl_and_ul_rate_labels_resolve_to_the_matching_direction()
	{
		HWiNFOSensor[] readings =
		[
			Reading("Intel Wi-Fi 6 AX201", "Current DL Rate", "kB/s", 1024),
			Reading("Intel Wi-Fi 6 AX201", "Current UL Rate", "kB/s", 512)
		];

		var download = SensorAliases.FindDownloadReading(readings);
		var upload = SensorAliases.FindUploadReading(readings);

		Assert.That(download?.ReadingName, Is.EqualTo("Current DL Rate"));
		Assert.That(upload?.ReadingName, Is.EqualTo("Current UL Rate"));
		Assert.That(NetworkSpeedConverter.ToMegabitsPerSecond(download), Is.EqualTo(8).Within(0.001));
	}

	[Test]
	public void Download_speed_labels_still_resolve()
	{
		HWiNFOSensor[] readings =
		[
			Reading("Realtek PCIe GbE Family Controller", "Download Speed", "MB/s", 12.5),
			Reading("Realtek PCIe GbE Family Controller", "Upload Speed", "MB/s", 3.25)
		];

		Assert.That(SensorAliases.FindDownloadReading(readings)?.Value, Is.EqualTo(12.5));
		Assert.That(SensorAliases.FindUploadReading(readings)?.Value, Is.EqualTo(3.25));
	}

	[Test]
	public void Cumulative_totals_are_never_mistaken_for_speeds()
	{
		HWiNFOSensor[] readings =
		[
			Reading("Intel Wi-Fi 6 AX201", "Downloaded Total", "GB", 41.2),
			Reading("Intel Wi-Fi 6 AX201", "Uploaded Total", "GB", 5.7)
		];

		Assert.That(SensorAliases.FindDownloadReading(readings), Is.Null);
		Assert.That(SensorAliases.FindUploadReading(readings), Is.Null);
	}

	[Test]
	public void Unlabeled_nic_rates_fall_back_to_the_nic_sensor()
	{
		HWiNFOSensor[] readings =
		[
			Reading("Killer E2600 Gigabit Ethernet", "Rate", "kB/s", 2048)
		];

		Assert.That(SensorAliases.FindDownloadReading(readings)?.Value, Is.EqualTo(2048));
	}

	[Test]
	public void Drive_used_percent_matches_drive_scoped_readings_only()
	{
		HWiNFOSensor[] readings =
		[
			Reading("Physical Memory", "Memory Used %", "%", 62),
			Reading("S.M.A.R.T.: KINGSTON SNV2S1000G", "Drive Used %", "%", 37)
		];

		Assert.That(SensorAliases.FindDriveUsedPercent(readings), Is.EqualTo(37));
	}

	[Test]
	public void Drive_free_space_converts_terabytes_to_gigabytes()
	{
		HWiNFOSensor[] readings =
		[
			Reading("S.M.A.R.T.: WDC WD40EFRX", "Drive Free Space", "TB", 1.5)
		];

		Assert.That(SensorAliases.FindDriveFreeGigabytes(readings), Is.EqualTo(1536));
	}

	[Test]
	public void Drive_lookups_return_null_without_matching_readings()
	{
		HWiNFOSensor[] readings =
		[
			Reading("S.M.A.R.T.: KINGSTON SNV2S1000G", "Drive Temperature", "°C", 41)
		];

		Assert.That(SensorAliases.FindDriveUsedPercent(readings), Is.Null);
		Assert.That(SensorAliases.FindDriveFreeGigabytes(readings), Is.Null);
	}

	private static readonly HWiNFOSensor[] NvidiaGpuReadings =
	[
		Reading("CPU [#0]: AMD Ryzen 7 5800X3D", "CPU (Tctl/Tdie)", "°C", 52),
		Reading("GPU [#0]: NVIDIA GeForce RTX 4070 Ti SUPER", "GPU Temperature", "°C", 34.7),
		Reading("GPU [#0]: NVIDIA GeForce RTX 4070 Ti SUPER", "GPU Memory Junction Temperature", "°C", 42),
		Reading("GPU [#0]: NVIDIA GeForce RTX 4070 Ti SUPER", "GPU Hot Spot Temperature", "°C", 43.9),
		Reading("GPU [#0]: NVIDIA GeForce RTX 4070 Ti SUPER", "GPU Fan1", "%", 30),
		Reading("GPU [#0]: NVIDIA GeForce RTX 4070 Ti SUPER", "GPU Fan1", "RPM", 1100),
		Reading("GPU [#0]: NVIDIA GeForce RTX 4070 Ti SUPER", "GPU Power", "W", 21.4),
		Reading("GPU [#0]: NVIDIA GeForce RTX 4070 Ti SUPER", "GPU Clock", "MHz", 2610),
		Reading("GPU [#0]: NVIDIA GeForce RTX 4070 Ti SUPER", "GPU Core Load", "%", 26),
		Reading("GPU [#0]: NVIDIA GeForce RTX 4070 Ti SUPER", "GPU Memory Usage", "%", 23.1)
	];

	[Test]
	public void Gpu_temperatures_match_their_exact_label()
	{
		Assert.That(
			SensorAliases.FindGpuReading(NvidiaGpuReadings, SensorAliases.GpuTemperatureLabels)?.Value,
			Is.EqualTo(34.7));
		Assert.That(
			SensorAliases.FindGpuReading(NvidiaGpuReadings, SensorAliases.GpuHotSpotTemperatureLabels)?.Value,
			Is.EqualTo(43.9));
		Assert.That(
			SensorAliases.FindGpuReading(NvidiaGpuReadings, SensorAliases.GpuMemoryJunctionTemperatureLabels)?.Value,
			Is.EqualTo(42));
	}

	[Test]
	public void Gpu_load_clock_and_power_resolve()
	{
		Assert.That(SensorAliases.FindGpuReading(NvidiaGpuReadings, SensorAliases.GpuUsageLabels)?.Value, Is.EqualTo(26));
		Assert.That(SensorAliases.FindGpuReading(NvidiaGpuReadings, SensorAliases.GpuMemoryUsageLabels)?.Value, Is.EqualTo(23.1));
		Assert.That(SensorAliases.FindGpuReading(NvidiaGpuReadings, SensorAliases.GpuClockLabels)?.Value, Is.EqualTo(2610));
		Assert.That(SensorAliases.FindGpuReading(NvidiaGpuReadings, SensorAliases.GpuPowerLabels)?.Value, Is.EqualTo(21.4));
	}

	[Test]
	public void Gpu_fan_rpm_skips_the_duty_cycle_reading_with_the_same_label()
	{
		var fan = SensorAliases.FindGpuReading(NvidiaGpuReadings, SensorAliases.GpuFanLabels, SensorAliases.IsRpmUnit);

		Assert.That(fan?.Value, Is.EqualTo(1100));
	}

	[Test]
	public void Gpu_lookups_ignore_cpu_sensors()
	{
		HWiNFOSensor[] readings =
		[
			Reading("CPU [#0]: Intel Core i7-12700K", "GPU Clock", "MHz", 1450)
		];

		Assert.That(SensorAliases.FindGpuReading(readings, SensorAliases.GpuClockLabels), Is.Null);
		Assert.That(SensorAliases.FindGpuName(readings), Is.Null);
	}

	[Test]
	public void Gpu_sensor_names_match_the_dgpu_and_bracketed_gpu_forms()
	{
		Assert.That(SensorAliases.IsGpuSensor("[dGPU #0]: AMD Radeon RX 6600"), Is.True);
		Assert.That(SensorAliases.IsGpuSensor("[GPU #1]: NVIDIA GeForce RTX 5070 Ti"), Is.True);
		Assert.That(SensorAliases.IsGpuSensor("GPU [#0]: NVIDIA GeForce RTX 4070 Ti"), Is.True);
		Assert.That(SensorAliases.IsGpuSensor("AMD Radeon RX 6800"), Is.True);
		Assert.That(SensorAliases.IsGpuSensor("CPU [#0]: AMD Ryzen 7 5800X3D"), Is.False);
		Assert.That(SensorAliases.IsGpuSensor("Motherboard GPU controller"), Is.False);
	}

	[Test]
	public void Gpu_aliases_resolve_when_the_sensor_name_is_the_adapter_model()
	{
		HWiNFOSensor[] readings =
		[
			Reading("AMD Radeon RX 6800", "GPU Temperature", "°C", 55, 10, 1)
		];

		Assert.That(SensorAliases.FindGpuName(readings), Is.EqualTo("AMD Radeon RX 6800"));
		Assert.That(
			SensorAliases.FindGpuReading(readings, SensorAliases.GpuTemperatureLabels)?.Value,
			Is.EqualTo(55));
	}

	[Test]
	public void Gpu_aliases_prefer_the_discrete_gpu_when_the_integrated_gpu_is_reported_first()
	{
		HWiNFOSensor[] readings =
		[
			Reading("[iGPU #0]: AMD Radeon 760M", "GPU Temperature", "°C", 45, 10, 1),
			Reading("AMD Radeon RX 6800", "GPU Temperature", "°C", 55, 11, 1),
			Reading("AMD Radeon RX 6800", "GPU Hot Spot Temperature", "°C", 72, 11, 2)
		];

		Assert.That(SensorAliases.FindGpuName(readings), Is.EqualTo("AMD Radeon RX 6800"));
		Assert.That(
			SensorAliases.FindGpuReading(readings, SensorAliases.GpuTemperatureLabels)?.Value,
			Is.EqualTo(55));
		Assert.That(
			SensorAliases.FindGpuReading(readings, SensorAliases.GpuHotSpotTemperatureLabels)?.Value,
			Is.EqualTo(72));
	}

	[Test]
	public void Gpu_aliases_are_unavailable_when_only_an_integrated_gpu_is_present()
	{
		HWiNFOSensor[] readings =
		[
			Reading("[iGPU #0]: AMD Radeon 760M", "GPU Temperature", "°C", 45, 10, 1)
		];

		Assert.That(SensorAliases.FindGpuName(readings), Is.Null);
		Assert.That(SensorAliases.FindGpuReading(readings, SensorAliases.GpuTemperatureLabels), Is.Null);
	}

	[Test]
	public void Gpu_aliases_do_not_fall_back_to_a_different_gpu()
	{
		HWiNFOSensor[] readings =
		[
			Reading("[dGPU #0]: AMD Radeon RX 6600", "GPU Temperature", "°C", 55, 10, 1),
			Reading("[GPU #1]: NVIDIA GeForce RTX 5070 Ti", "GPU Power", "W", 120, 11, 1)
		];

		Assert.That(SensorAliases.FindGpuReading(readings, SensorAliases.GpuPowerLabels), Is.Null);
	}

	[Test]
	public void The_gpu_name_is_the_first_discrete_gpu_sensor()
	{
		Assert.That(
			SensorAliases.FindGpuName(NvidiaGpuReadings),
			Is.EqualTo("GPU [#0]: NVIDIA GeForce RTX 4070 Ti SUPER"));
	}

	[Test]
	public void The_fixed_drive_fallback_reports_plausible_ranges()
	{
		var fixedDrive = SensorAliases.ReadFixedDrive();

		Assert.That(fixedDrive is null, Is.False);
		Assert.That(fixedDrive!.Value.UsedPercent, Is.InRange(0, 100));
		Assert.That(fixedDrive.Value.FreeGigabytes, Is.GreaterThanOrEqualTo(0));
	}
}
/// <summary>
/// The plugin's one config flow. It owns the refresh interval every gauge widget polls at, so the
/// stored key is part of the plugin's user data and must not be renamed.
/// </summary>
[TestFixture]
public sealed class PluginConfigFlowTests
{
	[Test]
	public async Task The_config_flow_completes_with_a_valid_interval()
	{
		var flow = new PluginConfigFlow();

		var start = await flow.StartAsync(null!, CancellationToken.None);
		var completed = await flow.SubmitAsync(
			PluginConfigFlow.StepId,
			new Dictionary<string, object?> { [PluginConfigFlow.RefreshKey] = 2.5 },
			null!,
			CancellationToken.None);

		Assert.That(start.Kind, Is.EqualTo(ConfigFlowResultKind.Step));
		Assert.That(completed.Kind, Is.EqualTo(ConfigFlowResultKind.Complete));
		Assert.That(completed.Values, Is.Not.Null);
		Assert.That(completed.Values!.TryGetValue(PluginConfigFlow.RefreshKey, out var stored), Is.True);
		Assert.That(stored!.Value, Is.EqualTo("2.5"));
	}

	[TestCase(0.1)]
	[TestCase(120)]
	[TestCase("fast")]
	public async Task The_config_flow_rejects_an_invalid_interval(object? raw)
	{
		var flow = new PluginConfigFlow();

		var rejected = await flow.SubmitAsync(
			PluginConfigFlow.StepId,
			new Dictionary<string, object?> { [PluginConfigFlow.RefreshKey] = raw },
			null!,
			CancellationToken.None);

		Assert.That(rejected.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
	}
}