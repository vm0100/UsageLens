using UsageLens.Core.Protobuf;

namespace UsageLens.Core.Storage;

internal static class TracePayloadDecoder
{
    public static DecodedTracePayload Decode(int stepTypeNum, ReadOnlySpan<byte> payloadBlob)
    {
        var userPrompt = string.Empty;
        var responseText = string.Empty;
        var thinkingSummary = string.Empty;
        double? thinkingDurationSec = null;
        List<string>? requestedTools = null;
        var toolSummary = string.Empty;
        var toolTargetDetail = string.Empty;

        if (payloadBlob.IsEmpty)
        {
            return new DecodedTracePayload(userPrompt, responseText, thinkingSummary, thinkingDurationSec, [], toolSummary, toolTargetDetail);
        }

        var reader = new ProtoWireReader(payloadBlob);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (stepTypeNum == 14 && field == 19 && wire == 2)
            {
                DecodeUserInput(reader.ReadLengthDelimitedSpan(), ref userPrompt);
            }
            else if (stepTypeNum == 15 && field == 20 && wire == 2)
            {
                DecodePlannerResponse(
                    reader.ReadLengthDelimitedSpan(),
                    ref responseText,
                    ref thinkingSummary,
                    ref thinkingDurationSec,
                    ref requestedTools);
            }
            else if (stepTypeNum == 132 && field == 140 && wire == 2)
            {
                DecodeGenericToolCall(reader.ReadLengthDelimitedSpan(), ref toolSummary, ref toolTargetDetail);
            }
            else if (stepTypeNum == 23 && field == 30 && wire == 2)
            {
                DecodeCompaction(reader.ReadLengthDelimitedSpan(), ref thinkingSummary);
            }
            else
            {
                reader.SkipField(wire);
            }
        }

        return new DecodedTracePayload(
            userPrompt,
            responseText,
            thinkingSummary,
            thinkingDurationSec,
            (IReadOnlyList<string>?)requestedTools ?? [],
            toolSummary,
            toolTargetDetail);
    }

    private static void DecodeUserInput(ReadOnlySpan<byte> slice, ref string userPrompt)
    {
        var ui = new ProtoWireReader(slice);
        while (ui.TryReadTag(out var uf, out var uw))
        {
            if (uf == 2 && uw == 2)
            {
                userPrompt = ui.ReadString().Trim();
            }
            else if (uf == 3 && uw == 2 && string.IsNullOrEmpty(userPrompt))
            {
                var sub = new ProtoWireReader(ui.ReadLengthDelimitedSpan());
                while (sub.TryReadTag(out var sf, out var sw))
                {
                    if (sf == 1 && sw == 2)
                    {
                        userPrompt = sub.ReadString().Trim();
                    }
                    else
                    {
                        sub.SkipField(sw);
                    }
                }
            }
            else
            {
                ui.SkipField(uw);
            }
        }
    }

    private static void DecodePlannerResponse(
        ReadOnlySpan<byte> slice,
        ref string responseText,
        ref string thinkingSummary,
        ref double? thinkingDurationSec,
        ref List<string>? requestedTools)
    {
        var pr = new ProtoWireReader(slice);
        while (pr.TryReadTag(out var pf, out var pw))
        {
            if (pf == 1 && pw == 2 && string.IsNullOrEmpty(responseText))
            {
                responseText = pr.ReadString().Trim();
            }
            else if (pf == 8 && pw == 2)
            {
                var modified = pr.ReadString().Trim();
                if (!string.IsNullOrEmpty(modified))
                {
                    responseText = modified;
                }
            }
            else if (pf == 3 && pw == 2)
            {
                thinkingSummary = pr.ReadString().Trim();
            }
            else if (pf == 7 && pw == 2)
            {
                var tc = new ProtoWireReader(pr.ReadLengthDelimitedSpan());
                while (tc.TryReadTag(out var tf, out var tw))
                {
                    if (tf == 2 && tw == 2)
                    {
                        var tn = tc.ReadString().Trim();
                        if (!string.IsNullOrEmpty(tn))
                        {
                            requestedTools ??= [];
                            requestedTools.Add(tn);
                        }
                    }
                    else
                    {
                        tc.SkipField(tw);
                    }
                }
            }
            else if (pf == 11 && pw == 2)
            {
                thinkingDurationSec = ProtoWireReader.DecodeDurationSeconds(pr.ReadLengthDelimitedSpan());
            }
            else
            {
                pr.SkipField(pw);
            }
        }
    }

    private static void DecodeGenericToolCall(ReadOnlySpan<byte> slice, ref string toolSummary, ref string toolTargetDetail)
    {
        var gt = new ProtoWireReader(slice);
        string? cmdLine = null;
        string? pathVal = null;
        string? queryVal = null;
        string? descVal = null;
        string? serverName = null;
        string? mcpToolName = null;

        while (gt.TryReadTag(out var gf, out var gw))
        {
            if (gf == 1 && gw == 2)
            {
                var (k, v) = ProtoWireReader.DecodeMapStringEntry(gt.ReadLengthDelimitedSpan());
                if (string.IsNullOrWhiteSpace(v))
                {
                    continue;
                }

                switch (k)
                {
                    case "toolSummary":
                        toolSummary = v.Trim();
                        break;
                    case "CommandLine":
                        cmdLine = v.Trim();
                        break;
                    case "Path":
                    case "TargetFile":
                    case "AbsolutePath":
                        pathVal = v.Trim();
                        break;
                    case "query":
                    case "Query":
                    case "SearchPath":
                        queryVal = v.Trim();
                        break;
                    case "Description":
                    case "Role":
                        descVal = v.Trim();
                        break;
                    case "ServerName":
                        serverName = v.Trim();
                        break;
                    case "ToolName":
                        mcpToolName = v.Trim();
                        break;
                }
            }
            else
            {
                gt.SkipField(gw);
            }
        }

        if (!string.IsNullOrEmpty(cmdLine))
        {
            toolTargetDetail = cmdLine;
        }
        else if (!string.IsNullOrEmpty(pathVal))
        {
            toolTargetDetail = pathVal;
        }
        else if (!string.IsNullOrEmpty(serverName) || !string.IsNullOrEmpty(mcpToolName))
        {
            toolTargetDetail = string.IsNullOrEmpty(serverName) ? mcpToolName! : $"{serverName} / {mcpToolName}";
        }
        else if (!string.IsNullOrEmpty(queryVal))
        {
            toolTargetDetail = queryVal;
        }
        else if (!string.IsNullOrEmpty(descVal))
        {
            toolTargetDetail = descVal;
        }
    }

    private static void DecodeCompaction(ReadOnlySpan<byte> slice, ref string thinkingSummary)
    {
        var ck = new ProtoWireReader(slice);
        while (ck.TryReadTag(out var cf, out var cw))
        {
            if (cf == 5 && cw == 2)
            {
                thinkingSummary = ck.ReadString().Trim();
            }
            else
            {
                ck.SkipField(cw);
            }
        }
    }
}
