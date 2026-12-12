// tests/Gordian.App.Tests/Capture/CaptureRecorderTextTests.cs
using System.Buffers;
using System.Text;
using System.Text.Json;
using Gordian.App.Capture;
using Gordian.Engine.Capture;
using Gordian.Engine.Events;
using Xunit;

namespace Gordian.App.Tests.Capture
{
    /// <summary>The timeline's text fields are UTF-8 as they are, accented letters and Japanese included (spec "Text").</summary>
    public class CaptureRecorderTextTests
    {
        [Fact]
        public void EntityNamesAndOptions_AreWrittenAsUtf8_NotEscaped()
        {
            var row = new CaptureRow
            {
                Frame = 1,
                Starts = new[] { new CaptureStart(0x010E62B1, "Ferreous Coffin é", CaptureItemKind.Routine, "tlk0") },
                Dialog = (CaptureDialogState.Choice, 15628, new[] { "Oui, s'il vous plaît.", "はい" }),
            };
            var buffer = new ArrayBufferWriter<byte>();
            using (var json = new Utf8JsonWriter(buffer, CaptureRecorder.JsonOptions)) row.WriteJson(json, 0);
            string text = Encoding.UTF8.GetString(buffer.WrittenSpan);
            Assert.Contains("\"entity_name\":\"Ferreous Coffin é\"", text);
            Assert.Contains("\"options\":[\"Oui, s'il vous plaît.\",\"はい\"]", text);
        }
    }
}
