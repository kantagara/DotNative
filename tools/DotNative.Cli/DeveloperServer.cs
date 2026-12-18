using ModelContextProtocol;
using ModelContextProtocol.Server;

internal static class DeveloperServer
{
    internal static async Task Run(string project, string version, CancellationToken stopping)
    {
        var file = ProjectDiscovery.Resolve(project);
        // Keep subprocess SDK selection and host probes outside the inspected directory.
        Environment.CurrentDirectory = AppContext.BaseDirectory;
        var options = new McpServerOptions
        {
            ServerInfo = new() { Name = "dotnative", Version = version },
            ToolCollection =
            [
                Read(
                    "project_info",
                    "Declared DotNative project metadata. Imports are not evaluated.",
                    () => ProjectDiscovery.Inspect(file)
                ),
                Read(
                    "list_devices",
                    "List local desktop targets, simulators, emulators and connected devices.",
                    ListDevices
                ),
                Read(
                    "doctor",
                    "Check the host toolchain without repairs. Optional platform is ios, mac, android, windows, linux or all.",
                    DoctorReport
                ),
            ],
        };
        if (PreviewInspector.ForProject(file) is { } inspector)
        {
            var preview = new LivePreview(inspector);
            options.ToolCollection.Add(
                Read(
                    "list_previews",
                    "Check the selected local preview for this project.",
                    preview.List
                )
            );
            options.ToolCollection.Add(
                Read(
                    "inspect_tree",
                    "Read up to 100 nodes with parent-local layout. Start at offset zero, then pass sessionId and revision for subsequent pages.",
                    preview.Tree
                )
            );
            options.ToolCollection.Add(
                Read(
                    "inspect_node",
                    "Read layout and style for a node at an exact sessionId and revision.",
                    preview.Node
                )
            );
            options.ToolCollection.Add(
                Read(
                    "get_selection",
                    "Read the current native preview pick, if any, with its session and revision. This is a rendered node, not a source location.",
                    preview.Selection
                )
            );
        }
        if (StudioChannel.ForProject(file) is { } channel)
        {
            var editor = new StudioTools(channel);
            options.ToolCollection.Add(
                Read(
                    "studio_document",
                    "Selected property in the open in-memory Tempo chart, with source line, session and document version.",
                    editor.Document
                )
            );
            options.ToolCollection.Add(
                Tool(
                    "propose_edit",
                    "Show a two-minute proposal in Studio for the selected Tempo chart literal. Wait for the user to approve in Studio.",
                    editor.Propose,
                    false
                )
            );
            options.ToolCollection.Add(
                Tool(
                    "apply_edit",
                    "Apply one exact proposal after approval in the Studio UI. In memory only. Never saves.",
                    editor.Apply,
                    false
                )
            );
        }
        await using var server = McpServer.Create(new StdioServerTransport(options), options);
        await server.RunAsync(stopping);
    }

    private static McpServerTool Read(string name, string description, Delegate handler) =>
        Tool(name, description, handler, true);

    private static McpServerTool Tool(
        string name,
        string description,
        Delegate handler,
        bool readOnly
    ) =>
        McpServerTool.Create(
            handler,
            new McpServerToolCreateOptions
            {
                Name = name,
                Description = description,
                ReadOnly = readOnly,
                Destructive = false,
                OpenWorld = false,
                UseStructuredContent = true,
            }
        );

    private sealed record Discovery(IReadOnlyList<Device> Devices, IReadOnlyList<string> Warnings);

    private static async Task<Discovery> ListDevices()
    {
        var warnings = new List<string>();
        var devices = await DeviceDiscovery.Discover(warnings.Add);
        return new(devices, warnings);
    }

    private sealed record Result(string Area, string Name, string Status, string Detail);

    private sealed record Report(Result[] Checks);

    private static Report DoctorReport(string? platform = null)
    {
        if (platform is not null and not "all" && !Toolchain.Platforms.Contains(platform))
            throw new McpException(
                "Unknown platform. Use ios, mac, android, windows, linux or all."
            );
        return new(
            Toolchain
                .Check(platform)
                .Select(c => new Result(c.Area, c.Name, c.Status.ToString(), c.Detail))
                .ToArray()
        );
    }

    private sealed record Target(
        string SessionId,
        string Platform,
        string Revision,
        int Count,
        uint? SelectedId
    );

    private sealed record Targets(Target[] Previews);

    private sealed record Pick(Target Preview, PreviewNode? Node);

    private sealed record Page(Target Preview, PreviewNode[] Nodes, int? NextOffset);

    private sealed class LivePreview(PreviewInspector inspector)
    {
        private static Target Describe(PreviewSnapshot view) =>
            new(view.SessionId, view.Platform, view.Revision, view.Nodes.Length, view.SelectedId);

        private async Task<PreviewSnapshot> Capture(CancellationToken token)
        {
            try
            {
                return await inspector.CaptureAsync(token);
            }
            catch (Exception ex)
                when (!token.IsCancellationRequested
                    && ex
                        is IOException
                            or OperationCanceledException
                            or System.Text.Json.JsonException
                            or InvalidDataException
                            or UnauthorizedAccessException
                )
            {
                throw new McpException(
                    "Preview unavailable. Check project, renderer version and DOTNATIVE_INSPECT."
                );
            }
        }

        public async Task<Targets> List(CancellationToken token)
        {
            try
            {
                return new([Describe(await Capture(token))]);
            }
            catch (McpException)
            {
                return new([]);
            }
        }

        private static void Verify(PreviewSnapshot view, string? sessionId, string? revision)
        {
            if (sessionId != view.SessionId || revision != view.Revision)
                throw new McpException("Stale preview. Fetch the first page again.");
        }

        public async Task<Pick> Selection(CancellationToken token)
        {
            var view = await Capture(token);
            return new(Describe(view), view.Nodes.FirstOrDefault(n => n.Id == view.SelectedId));
        }

        public async Task<Page> Tree(
            CancellationToken token,
            int offset = 0,
            string? sessionId = null,
            string? revision = null
        )
        {
            var view = await Capture(token);
            if (offset != 0 || sessionId != null || revision != null)
                Verify(view, sessionId, revision);
            if (offset < 0 || offset >= view.Nodes.Length)
                throw new McpException("Invalid offset.");
            int end = Math.Min(offset + 100, view.Nodes.Length);
            return new(
                Describe(view),
                view.Nodes[offset..end],
                end < view.Nodes.Length ? end : null
            );
        }

        public async Task<PreviewNode> Node(
            string sessionId,
            string revision,
            uint nodeId,
            CancellationToken token
        )
        {
            var view = await Capture(token);
            Verify(view, sessionId, revision);
            return view.Nodes.FirstOrDefault(n => n.Id == nodeId)
                ?? throw new McpException("Unknown node.");
        }
    }

    private sealed class StudioTools(StudioChannel channel)
    {
        public Task<StudioReply> Document(CancellationToken token) => Call(new("read"), token);

        public Task<StudioReply> Propose(
            string session,
            long version,
            string property,
            int value,
            CancellationToken token
        ) => Call(new("propose", session, version, property, value), token);

        public Task<StudioReply> Apply(
            string session,
            long version,
            string proposalId,
            CancellationToken token
        ) => Call(new("apply", session, version, ProposalId: proposalId), token);

        private async Task<StudioReply> Call(StudioRequest request, CancellationToken token)
        {
            try
            {
                var reply = await channel.CallAsync(request, token);
                if (
                    reply.Status
                    is not ("Tempo/App.cs · Chart" or "Review in Studio" or "Applied in memory.")
                )
                    throw new McpException(reply.Status);
                return reply;
            }
            catch (Exception ex)
                when (!token.IsCancellationRequested
                    && ex
                        is IOException
                            or OperationCanceledException
                            or UnauthorizedAccessException
                            or InvalidDataException
                            or System.Text.Json.JsonException
                )
            {
                throw new McpException(
                    "Studio unavailable. Check the workspace and key, then read the document before retrying."
                );
            }
        }
    }
}
