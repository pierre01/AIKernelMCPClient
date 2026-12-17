using Lights.Common;
using Lights.Common.Serialization;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Lights.RestApi.Mcp;

[McpServerToolType]
public static partial class LightsMcpTools
{
    [GeneratedRegex("^[0-9A-Fa-f]{6}$")]
    private static partial Regex ColorRegex();

    private static Light[] AllLights =>  House.Instance.Lights;
    private static Room[] AllRooms =>  House.Instance.Rooms;

    [McpServerTool, Description(
        "List all lights with their LightId, Name, RoomId, current State, Brightness, Color, and Capabilities. " +
        "Use this to discover light IDs, check current status, or select lights for UpdateLights. " +
        "For a room command, use GetAllRooms to find its RoomId, then select every light with that RoomId unless the user names specific lights. " +
        "Light names can repeat in different rooms. For a whole-house command, select all returned LightId values. " +
        "Fetch again when you need current status; previously returned states may be stale.")]
    public static List<Light> GetAllLights()
    {
        Debug.WriteLine(">> MCP GetAllLights");
        return AllLights.ToList();
    }

    [McpServerTool, Description(
        "List all rooms with their RoomId, Name, and Floor. Use this to resolve a room name to its ID " +
        "or discover available floor numbers before selecting lights. Floor is the actual stored number, not a zero-based index. " +
        "Match RoomId to the RoomId on lights from GetAllLights. Room details can be reused during the conversation.")]
    public static List<Room> GetAllRooms()
    {
        Debug.WriteLine(">> MCP GetAllRooms");
        return AllRooms.ToList();
    }

    [McpServerTool, Description(
        "Get one room's RoomId, Name, and Floor when its ID is already known. Returns null if the room does not exist. " +
        "Use GetAllRooms instead when you only know the room name. This tool does not return the room's lights.")]
    public static Room? GetRoom([Description("RoomId returned by GetAllRooms; use the exact ID, including 0 when returned. Do not use a light ID or floor number.")] int roomId)
        => AllRooms.FirstOrDefault(r => r.RoomId == roomId);

    [McpServerTool, Description(
        "Get one light's current state, brightness, color, capabilities, name, and RoomId when its LightId is already known. " +
        "Returns null if the light does not exist. Use GetAllLights to find IDs by light name or room. This tool does not change the light.")]
    public static Light? GetLight([Description("LightId returned by GetAllLights or GetLightsOnFloor; use the exact ID, including 0 when returned. Do not use a room ID.")] int lightId)
        => AllLights.FirstOrDefault(l => l.LightId == lightId);

    [McpServerTool, Description(
        "List all lights in rooms on one floor, including their LightId, RoomId, current state, brightness, color, and capabilities. " +
        "Use this for floor-wide commands, then pass the returned LightId values to UpdateLights. " +
        "Use GetAllRooms to discover floor numbers. Returns an empty list if no lights are on that floor.")]
    public static List<Light> GetLightsOnFloor([Description("Exact Floor value from GetAllRooms, for example 1 for the first floor or 2 for the second floor in this house. This is not a RoomId.")] int floor)
    {
        var roomsOnFloor = AllRooms.Where(r => r.Floor == floor).Select(r => r.RoomId).ToHashSet();
        return AllLights.Where(l => roomsOnFloor.Contains(l.RoomId)).ToList();
    }

    [McpServerTool, Description(
        "Change one or more lights by LightId, applying the same supplied settings to every selected light. " +
        "Discover IDs and capabilities with the read tools; do not invent IDs. Supply at least one of state, brightness, or color; " +
        "omit settings the user did not request so they stay unchanged. Brightness and color do not turn a light on; include state='On' when needed. " +
        "Only set brightness on lights with IsDimmable=true and color on lights with CanChangeColor=true; all lights support On/Off. " +
        "Use separate calls for groups needing different settings or capabilities. " +
        "Returns a result per distinct LightId: success, partial (unsupported or invalid settings were skipped; valid settings still apply), " +
        "or failed (light not found), with error details where applicable. Check each result before reporting completion. " +
        "Results contain statuses, not updated light values; use a read tool if you need the resulting values.")]
    public static PatchResponse UpdateLights(
        [Description("Non-empty array of LightId values from the read tools, even for a single light, e.g. [0]. For a room or floor command, include all matching lights. Duplicate IDs are processed once.")] int[] lightIds,
        [Description("Optional power state: 'On' or 'Off' (case-insensitive). Omit or pass null to keep the current state. Use 'Off' to turn lights off; brightness is a separate setting.")] string? state = null,
        [Description("Optional integer brightness percentage from 0 to 100 inclusive, e.g. 50 for medium brightness. Requires IsDimmable=true. Omit or pass null to keep brightness unchanged; this does not change On/Off state.")] int? brightness = null,
        [Description("Optional RGB color as exactly six hexadecimal digits RRGGBB without '#', e.g. 'FF0000' for red or 'FFFFFF' for white. Requires CanChangeColor=true. Convert named colors to RGB; Kelvin values are not accepted. Omit or pass null to keep color unchanged; this does not change On/Off state.")] string? color = null)
    {
        if (lightIds == null || lightIds.Length == 0)
            return new PatchResponse(Array.Empty<UpdateLightResponse>());

        var results = new List<UpdateLightResponse>();

        foreach (var lightId in lightIds.Distinct())
        {
            var light = AllLights.FirstOrDefault(l => l.LightId == lightId);
            if (light == null)
            {
                results.Add(new UpdateLightResponse(lightId, "failed", "Light not found"));
                continue;
            }

            var errors = new List<string>();
            var partial = false;

            if (brightness.HasValue)
            {
                if (!light.Capabilities.IsDimmable)
                {
                    partial = true;
                    errors.Add("This light does not support Brightness changes (IsDimmable = false)");
                }
                else if (brightness.Value is < 0 or > 100)
                {
                    partial = true;
                    errors.Add("Brightness value must be between 0 and 100");
                }
                else light.Brightness = brightness.Value;
            }

            if (!string.IsNullOrEmpty(color))
            {
                if (!light.Capabilities.CanChangeColor)
                {
                    partial = true;
                    errors.Add("Color cannot be changed");
                }
                else if (!ColorRegex().IsMatch(color))
                {
                    partial = true;
                    errors.Add($"Request Color invalid format:({color}). Must be in the format 'RRGGBB'");
                }
                else light.Color = color;
            }

            if (!string.IsNullOrEmpty(state))
            {
                if (!Enum.TryParse<LightState>(state, true, out var newState))
                {
                    partial = true;
                    errors.Add($"{state} is an invalid State. Use 'On' or 'Off'");
                }
                else light.State = newState;
            }

            results.Add(new UpdateLightResponse(
                lightId,
                partial ? "partial" : "success",
                partial ? string.Join("; ", errors) : null));
        }

        return new PatchResponse(results.ToArray());
    }
}

