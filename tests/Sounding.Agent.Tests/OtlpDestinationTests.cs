namespace Sounding.Agent.Tests;

public sealed class OtlpDestinationTests
{
    private static OtlpDestination Resolve(params (string Name, string Value)[] variables) =>
        OtlpDestination.Resolve(name => variables.FirstOrDefault(v => v.Name == name).Value);

    [Theory]
    [InlineData("http://collector:4318", "http://collector:4318/v1/logs", "http://collector:4318/v1/metrics")]
    [InlineData("https://otlp.example.com/otlp/", "https://otlp.example.com/otlp/v1/logs", "https://otlp.example.com/otlp/v1/metrics")]
    [InlineData("https://otlp.example.com/otlp", "https://otlp.example.com/otlp/v1/logs", "https://otlp.example.com/otlp/v1/metrics")]
    public void The_shared_endpoint_is_a_root_for_each_signals_path(string endpoint, string logs, string metrics)
    {
        var destination = Resolve(("OTEL_EXPORTER_OTLP_ENDPOINT", endpoint));

        Assert.Equal(new Uri(logs), destination.Logs.Endpoint);
        Assert.Equal(new Uri(metrics), destination.Metrics.Endpoint);
        Assert.False(destination.Logs.Grpc);
    }

    [Fact]
    public void A_signals_own_endpoint_is_used_as_it_is()
    {
        var destination = Resolve(
            ("OTEL_EXPORTER_OTLP_ENDPOINT", "http://collector:4318"),
            ("OTEL_EXPORTER_OTLP_LOGS_ENDPOINT", "http://logs.example.com/ingest"));

        Assert.Equal(new Uri("http://logs.example.com/ingest"), destination.Logs.Endpoint);
        Assert.Equal(new Uri("http://collector:4318/v1/metrics"), destination.Metrics.Endpoint);
    }

    [Fact]
    public void Metrics_go_beside_logs_when_only_the_logs_endpoint_is_set()
    {
        var destination = Resolve(("OTEL_EXPORTER_OTLP_LOGS_ENDPOINT", "http://collector:4318/v1/logs"));

        Assert.Equal(new Uri("http://collector:4318/v1/metrics"), destination.Metrics.Endpoint);
    }

    [Fact]
    public void Over_HTTP_captures_are_asked_for_at_the_destination_unless_the_dashboard_is_set()
    {
        Assert.Equal(new Uri("http://dashboard:4318/"), Resolve(("OTEL_EXPORTER_OTLP_ENDPOINT", "http://dashboard:4318")).Dashboard);
        Assert.Equal(new Uri("http://dashboard:4318/"), Resolve(("SOUNDING_OTLP_ENDPOINT", "http://dashboard:4318")).Dashboard);
        Assert.Equal(new Uri("http://sounding:4318/"), Resolve(
            ("OTEL_EXPORTER_OTLP_ENDPOINT", "http://collector:4318"), ("SOUNDING_DASHBOARD_URL", "http://sounding:4318")).Dashboard);
    }

    [Fact]
    public void Metrics_go_to_the_dashboard_only_when_it_is_the_destination()
    {
        Assert.True(Resolve(("SOUNDING_OTLP_ENDPOINT", "http://dashboard:4318")).MetricsToDashboard);
        Assert.True(Resolve(("SOUNDING_OTLP_ENDPOINT", "http://dashboard:4318"), ("SOUNDING_DASHBOARD_URL", "http://dashboard:4318/")).MetricsToDashboard);
        Assert.False(Resolve(("SOUNDING_OTLP_ENDPOINT", "http://collector:4318"), ("SOUNDING_DASHBOARD_URL", "http://dashboard:4318")).MetricsToDashboard);
        Assert.False(Resolve(
            ("OTEL_EXPORTER_OTLP_ENDPOINT", "http://dashboard:4318"),
            ("OTEL_EXPORTER_OTLP_METRICS_ENDPOINT", "http://metrics.example.com/v1/metrics")).MetricsToDashboard);
        Assert.False(Resolve(("OTEL_EXPORTER_OTLP_ENDPOINT", "http://collector:4317"), ("OTEL_EXPORTER_OTLP_PROTOCOL", "grpc")).MetricsToDashboard);
    }

    [Fact]
    public void gRPC_uses_the_endpoint_as_it_is_and_has_no_dashboard_of_its_own()
    {
        var destination = Resolve(("OTEL_EXPORTER_OTLP_ENDPOINT", "http://collector:4317"), ("OTEL_EXPORTER_OTLP_PROTOCOL", "grpc"));

        Assert.True(destination.Logs.Grpc);
        Assert.Equal(new Uri("http://collector:4317"), destination.Logs.Endpoint);
        Assert.Equal(new Uri("http://collector:4317"), destination.Metrics.Endpoint);
        Assert.Null(destination.Dashboard);
    }

    [Fact]
    public void Settings_of_a_signal_come_before_the_shared_ones()
    {
        var destination = Resolve(
            ("OTEL_EXPORTER_OTLP_ENDPOINT", "https://collector:4318"),
            ("OTEL_EXPORTER_OTLP_HEADERS", "authorization=Bearer shared"),
            ("OTEL_EXPORTER_OTLP_LOGS_HEADERS", "authorization=Bearer logs"),
            ("OTEL_EXPORTER_OTLP_TIMEOUT", "2500"),
            ("OTEL_EXPORTER_OTLP_METRICS_COMPRESSION", "none"),
            ("OTEL_EXPORTER_OTLP_CERTIFICATE", "/certs/ca.pem"));

        Assert.Equal("authorization=Bearer logs", destination.Logs.Headers);
        Assert.Equal("authorization=Bearer shared", destination.Metrics.Headers);
        Assert.Equal(TimeSpan.FromMilliseconds(2500), destination.Metrics.Timeout);
        Assert.True(destination.Logs.Gzip);
        Assert.False(destination.Metrics.Gzip);
        Assert.Equal("/certs/ca.pem", destination.Metrics.Certificate);
    }

    [Fact]
    public void The_defaults_are_gzip_and_10_seconds()
    {
        var logs = Resolve(("OTEL_EXPORTER_OTLP_ENDPOINT", "http://collector:4318")).Logs;

        Assert.True(logs.Gzip);
        Assert.Equal(TimeSpan.FromSeconds(10), logs.Timeout);
    }

    [Fact]
    public void Sounding_settings_replace_all_of_the_applications()
    {
        var destination = Resolve(
            ("SOUNDING_OTLP_ENDPOINT", "https://sounding:4318"),
            ("SOUNDING_OTLP_CERTIFICATE", "/sounding/ca.pem"),
            ("OTEL_EXPORTER_OTLP_ENDPOINT", "https://vendor.example.com"),
            ("OTEL_EXPORTER_OTLP_HEADERS", "api-key=the-applications"),
            ("OTEL_EXPORTER_OTLP_PROTOCOL", "grpc"),
            ("OTEL_EXPORTER_OTLP_CLIENT_CERTIFICATE", "/app/client.pem"));

        foreach (var signal in (OtlpSignal[])[destination.Logs, destination.Metrics])
        {
            Assert.Equal("sounding", signal.Endpoint.Host);
            Assert.Null(signal.Headers);
            Assert.False(signal.Grpc);
            Assert.Null(signal.ClientCertificate);
            Assert.Equal("/sounding/ca.pem", signal.Certificate);
        }

        Assert.Equal(new Uri("https://sounding:4318/v1/logs"), destination.Logs.Endpoint);
    }

    [Fact]
    public void Without_a_destination_the_message_names_the_variables_to_set()
    {
        var error = Assert.Throws<OtlpConfigurationException>(() => Resolve(("OTEL_EXPORTER_OTLP_HEADERS", "a=b")));

        Assert.Contains("OTEL_EXPORTER_OTLP_ENDPOINT", error.Message);
        Assert.Contains("SOUNDING_OTLP_ENDPOINT", error.Message);
    }

    [Theory]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "collector:4318", "isn't an http:// or https:// address")]
    [InlineData("OTEL_EXPORTER_OTLP_PROTOCOL", "http/json", "use http/protobuf or grpc")]
    [InlineData("OTEL_EXPORTER_OTLP_TIMEOUT", "10s", "milliseconds")]
    [InlineData("OTEL_EXPORTER_OTLP_COMPRESSION", "zstd", "use gzip or none")]
    [InlineData("OTEL_EXPORTER_OTLP_HEADERS", "no-value", "key=value")]
    [InlineData("OTEL_EXPORTER_OTLP_CLIENT_CERTIFICATE", "/certs/client.pem", "needs its key")]
    public void A_setting_that_cannot_work_is_named(string name, string value, string message)
    {
        var variables = name == "OTEL_EXPORTER_OTLP_ENDPOINT"
            ? new[] { (name, value) }
            : new[] { ("OTEL_EXPORTER_OTLP_ENDPOINT", "http://collector:4318"), (name, value) };

        Assert.Contains(message, Assert.Throws<OtlpConfigurationException>(() => Resolve(variables)).Message);
    }

    [Fact]
    public void Headers_are_key_value_pairs_with_percent_encoded_values()
    {
        Assert.Equal(
            [new("authorization", "Bearer abc=="), new("x-scope", "a,b")],
            OtlpDestination.ParseHeaders(" authorization = Bearer%20abc%3D%3D , x-scope=a%2Cb ").ToArray());
    }

    [Fact]
    public void The_applications_OTEL_variables_leave_the_agents_process()
    {
        Environment.SetEnvironmentVariable("OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY", "disk");
        Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT", "http://collector:4318");
        Environment.SetEnvironmentVariable("SOUNDING_TEST_KEPT", "yes");
        try
        {
            OtlpDestination.RemoveOtelVariables();

            Assert.Null(Environment.GetEnvironmentVariable("OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY"));
            Assert.Null(Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT"));
            Assert.Equal("yes", Environment.GetEnvironmentVariable("SOUNDING_TEST_KEPT"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("SOUNDING_TEST_KEPT", null);
        }
    }
}
