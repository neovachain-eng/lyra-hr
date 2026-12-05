using System.Text.Json;
using LyraHR;
using Xunit;

namespace LyraHR.Tests;

public sealed class DeviceConnectionProtocolTests
{
    [Fact]
    public void WifiInfoMessage_DeserializesConnectionCredentials()
    {
        const string json = """
            {
              "event": "wifi_info",
              "ssid": "NOVA-ABC123",
              "password": "0123456789ABCDEF",
              "host": "192.168.4.1",
              "port": 8765,
              "persisted": true
            }
            """;

        var message = JsonSerializer.Deserialize<DeviceMessage>(
            json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        Assert.NotNull(message);
        Assert.Equal("wifi_info", message.Event);
        Assert.Equal("NOVA-ABC123", message.Ssid);
        Assert.Equal("0123456789ABCDEF", message.Password);
        Assert.Equal("192.168.4.1", message.Host);
        Assert.Equal(8765, message.Port);
        Assert.True(message.Persisted);
    }

    [Fact]
    public void HeartbeatAcknowledgement_DeserializesTransportChannel()
    {
        const string json = """{"event":"heartbeat_ack","channel":"wifi"}""";

        var message = JsonSerializer.Deserialize<DeviceMessage>(
            json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        Assert.NotNull(message);
        Assert.Equal("heartbeat_ack", message.Event);
    }

    [Fact]
    public void ExistingFingerprintMessages_RemainCompatible()
    {
        const string json = """{"event":"fingerprint","id":12,"confidence":87}""";

        var message = JsonSerializer.Deserialize<DeviceMessage>(json);

        Assert.NotNull(message);
        Assert.Equal("fingerprint", message.Event);
        Assert.Equal(12, message.Id);
        Assert.Equal(87, message.Confidence);
        Assert.Null(message.Ssid);
    }
}
