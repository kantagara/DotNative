using DotNative;
using DotNative.Hosting;
using Microsoft.Extensions.DependencyInjection;

internal static partial class NavigationCompletenessTests
{
    public static void Run()
    {
        RoutePatterns();
        DeepLinkParsing();
        TypedArgumentsAndResults();
        RoutesDeepLinksAndRestoration();
        ProcessRestoration();
        ActivationsOpenOnlyMatchingLinks();
        NativeModalPresentation();
        ModalConfirmationTimeout();
        ComposedModals();
        PopGuards();
        HotReloadKeepsArguments();
        WireContract();
    }

    private static RouteTable Table()
    {
        var routes = new RouteTable();
        routes.Schemes.Add("myapp");
        routes.Hosts.Add("example.test");
        routes
            .Map<Home>("/", "Home")
            .Map<Product>(
                "/product/{id:int}",
                "Product",
                match => new ProductArgs(match.Get<int>("id"))
            )
            .Map<Reviews>("/product/{id:int}/reviews")
            .Map<Named>("/product/featured")
            .Map<Named>("/user/{name}")
            .Map<Named>("/files/{*path}");
        return routes;
    }

    private static void RoutePatterns()
    {
        var routes = Table();
        Require(routes.TryMatch("/product/42?tab=specs&x=a%20b", out var match));
        Require(match!.Route.ScreenType == typeof(Product) && match.Get<int>("id") == 42);
        Require(match.Query["tab"] == "specs" && match.Query["x"] == "a b");
        Require(match.Location == "/product/42?tab=specs&x=a%20b");
        // Literal segments beat parameters; typed parameters reject other values.
        Require(
            routes.TryMatch("/product/featured", out match)
                && match.Route.ScreenType == typeof(Named)
        );
        Require(!routes.TryMatch("/product/abc", out _));
        Require(!routes.TryMatch("/product/99999999999", out _));
        Require(
            routes.TryMatch("/user/J%C3%BCrgen", out match) && match.Get<string>("name") == "Jürgen"
        );
        Require(
            routes.TryMatch("/files/a/b/c.txt", out match)
                && match.Get<string>("path") == "a/b/c.txt"
        );
        Require(routes.TryMatch("/PRODUCT/7/", out match) && match.Get<int>("id") == 7);
        // Decoded separators cannot address another route.
        Require(!routes.TryMatch("/user/a%2Fb", out _));
        Require(!routes.TryMatch("product/1", out _) && !routes.TryMatch("", out _));
        foreach (
            var invalid in new[]
            {
                "product",
                "/a//b",
                "/{id:int",
                "/{x}/{x}",
                "/{*a}/b",
                "/{id:weird}",
                "/a?b",
                "/{1x}",
            }
        )
            Throws<ArgumentException>(() => new RouteTable().Map<Home>(invalid));
        Throws<ArgumentException>(() => Table().Map<Home>("/"));
        Throws<ArgumentException>(() => new RouteTable().Map("/x", typeof(string)));
    }

    private static void DeepLinkParsing()
    {
        var routes = Table();
        Require(routes.TryResolveStack("myapp://product/42/reviews?sort=new", out var stack));
        Require(
            stack!
                .Select(x => x.Location)
                .SequenceEqual(["/", "/product/42", "/product/42/reviews?sort=new"])
        );
        Require(routes.TryResolveStack("myapp:///product/5", out stack) && stack.Count == 2);
        Require(
            routes.TryResolveStack("https://EXAMPLE.test/product/5#top", out stack)
                && stack[^1].Get<int>("id") == 5
        );
        Require(routes.TryResolveStack("/product/5", out stack) && stack.Count == 2);
        // Foreign schemes/hosts, unmapped leaves and protocol-relative paths are rejected.
        foreach (
            var rejected in new[]
            {
                "https://evil.test/product/5",
                "other://product/5",
                "myapp://product/5/unknown",
                "//example.test/product/5",
                "javascript:alert(1)",
                "",
                "   ",
                "myapp://product/" + new string('1', 17000),
            }
        )
            Require(!routes.TryResolveStack(rejected, out _));
        // Unmapped intermediate prefixes are skipped.
        Require(routes.TryResolveStack("myapp://files/a/b", out stack));
        Require(stack!.Select(x => x.Location).SequenceEqual(["/", "/files/a", "/files/a/b"]));
    }

    private static (
        Navigator Navigator,
        Dispatcher Dispatcher,
        DispatcherSynchronizationContext Context,
        ServiceProvider Services
    ) Create(bool native, TimeSpan? timeout = null)
    {
        var dispatcher = new Dispatcher();
        var services = new ServiceCollection()
            .AddDotNativeNavigation()
            .AddScoped<Counter>()
            .BuildServiceProvider();
        var navigator = new Navigator(
            services.GetRequiredService<IServiceScopeFactory>(),
            dispatcher
        )
        {
            NativePresentation = native,
            NativeModalConfirmation = native,
            Routes = Table(),
            NativeConfirmationTimeout = timeout ?? TimeSpan.FromSeconds(5),
        };
        return (navigator, dispatcher, new DispatcherSynchronizationContext(dispatcher), services);
    }

    private static T Run<T>(DispatcherSynchronizationContext context, Func<T> action)
    {
        T result = default!;
        context.Run(() => result = action());
        return result;
    }

    private static void TypedArgumentsAndResults()
    {
        var (navigator, dispatcher, context, services) = Create(native: false);
        Pump(Run(context, () => navigator.PushAsync<Home>()), dispatcher);
        var result = Run(
            context,
            () => navigator.PushAsync<Product, string>(new ProductArgs(7), "P")
        );
        var product = (Product)navigator.Current!;
        Require(product.Args.Id == 7 && product.Route.GetArguments<ProductArgs>().Id == 7);
        Require(product.Route.Location is null && !result.IsCompleted);
        Require(Run(context, () => navigator.PopAsync("bought")).Result);
        Pump(result, dispatcher);
        Require(result.Result == "bought" && product.Disposed);
        // Pop without a value, and a mismatched result type.
        var cancelled = Run(
            context,
            () => navigator.PushAsync<Product, string>(new ProductArgs(8))
        );
        Pump(Run(context, () => navigator.PopAsync()), dispatcher);
        Pump(cancelled, dispatcher);
        Require(cancelled.Result is null);
        var mismatch = Run(context, () => navigator.PushAsync<Product, int>(new ProductArgs(9)));
        Pump(Run(context, () => navigator.PopAsync("text")), dispatcher);
        Throws<InvalidCastException>(() => Pump(mismatch, dispatcher));
        // A screen without an argument constructor still gets them through RouteContext.
        var plain = Run(context, () => navigator.PushAsync<Named, object>(new ProductArgs(3)));
        Require(((Named)navigator.Current!).Route.GetArguments<ProductArgs>().Id == 3);
        Pump(Run(context, () => navigator.DisposeAsync().AsTask()), dispatcher);
        Pump(plain, dispatcher);
        Require(plain.Result is null);
        services.Dispose();
    }

    private static void RoutesDeepLinksAndRestoration()
    {
        var (navigator, dispatcher, context, services) = Create(native: false);
        Pump(Run(context, () => navigator.PushRouteAsync("/")), dispatcher);
        var routed = Run(context, () => navigator.PushRouteAsync<bool>("/product/12?ref=mail"));
        var product = (Product)navigator.Current!;
        Require(product.Args.Id == 12 && product.Route.Match!.Query["ref"] == "mail");
        Require(navigator.SaveState().SequenceEqual(["/", "/product/12?ref=mail"]));
        Throws<ArgumentException>(() =>
            Run(context, () => navigator.PushRouteAsync("/missing")).GetAwaiter().GetResult()
        );
        // A deep link replaces the stack; replaced screens complete with default.
        Require(Run(context, () => navigator.OpenUriAsync("myapp://product/5/reviews")).Result);
        dispatcher.Drain();
        Pump(routed, dispatcher);
        Require(!routed.Result && product.Disposed && navigator.Count == 3);
        Require(
            navigator.Current is Reviews
                && navigator.SaveState().SequenceEqual(["/", "/product/5", "/product/5/reviews"])
        );
        Require(
            !Run(context, () => navigator.OpenUriAsync("myapp://nowhere")).Result
                && navigator.Count == 3
        );
        // Typed pushes are not restorable and end the saved prefix.
        Pump(Run(context, () => navigator.PushAsync<Named>()), dispatcher);
        Require(navigator.SaveState().Count == 3);
        Require(Run(context, () => navigator.RestoreAsync(["/", "/product/77"])).Result);
        Require(navigator.Count == 2 && ((Product)navigator.Current!).Args.Id == 77);
        Require(
            !Run(context, () => navigator.RestoreAsync(["/", "/gone"])).Result
                && navigator.Count == 2
        );
        Pump(Run(context, () => navigator.DisposeAsync().AsTask()), dispatcher);
        services.Dispose();
    }

    private static void ActivationsOpenOnlyMatchingLinks()
    {
        var dispatcher = new Dispatcher();
        Navigator? navigator = null;
        IApplicationActivations? activations = null;
        using var session = ApplicationSession.Start(
            () =>
            {
                var builder = DotNativeApplication.CreateBuilder();
                builder.Services.AddSingleton(new PresentationTarget(NativePlatform.Unknown));
                builder.Services.AddDotNativeNavigation(options =>
                {
                    options.HandleDeepLinks = true;
                    options.Routes.Schemes.Add("myapp");
                    options
                        .Routes.Map<Home>("/")
                        .Map<Product>(
                            "/product/{id:int}",
                            null,
                            m => new ProductArgs(m.Get<int>("id"))
                        );
                });
                builder.Services.AddScoped<Counter>();
                var app = builder.Build();
                activations = app.Services.GetRequiredService<IApplicationActivations>();
                navigator = app.Services.GetRequiredService<Navigator>();
                navigator.PushAsync<Home>().GetAwaiter().GetResult();
                app.Run<NavigationHost>();
            },
            dispatcher,
            new NativeModel(),
            320,
            600
        );
        session.Host.DispatchInput(0, NativeEventKind.OpenUri, 0, "myapp://product/31");
        session.Host.DispatchInput(0, NativeEventKind.OpenUri, 0, "https://unrelated.test/x");
        session.Host.DispatchInput(0, NativeEventKind.OpenNotification, 0, "{\"id\":1}");
        for (int i = 0; i < 20 && navigator!.Count != 2; ++i)
        {
            dispatcher.Drain();
            Thread.Sleep(1);
        }
        Require(navigator!.Count == 2 && ((Product)navigator.Current!).Args.Id == 31);
        // Unmatched activations keep the existing delivery.
        var pending = activations!.ReadPending();
        Require(pending.Count == 2 && pending[0].Payload == "https://unrelated.test/x");
        Pump(session.DisposeAsync().AsTask(), dispatcher);
    }

    private static NativeModalNode ModalNode(Navigator navigator, int index = 0)
    {
        var presentation = (NativeNavigationNode)
            navigator.BuildPresentation(new BuildContext(new BuildContext.Lifetime()));
        var root = (NativeNavigationPage)presentation.Children[0];
        return (NativeModalNode)root.Children[1 + index];
    }

    private static void NativeModalPresentation()
    {
        var (navigator, dispatcher, context, services) = Create(native: true);
        Throws<InvalidOperationException>(() =>
            Run(context, () => navigator.PresentAsync<Named, string>()).GetAwaiter().GetResult()
        );
        Pump(Run(context, () => navigator.PushAsync<Home>()), dispatcher);
        bool? detent = null;
        var options = new ModalOptions
        {
            Detents = [SheetDetent.Medium, SheetDetent.Large, SheetDetent.Fixed(320)],
            SelectedDetent = 1,
            DetentChanged = index => detent = index == 2,
        };
        var result = Run(
            context,
            () => navigator.PresentAsync<Product, string>(options, new ProductArgs(4))
        );
        var host = ModalNode(navigator);
        Require(host.Presented && host.Options.Detents.Count == 3 && navigator.ModalCount == 1);
        // Navigation is busy until the platform confirms the presentation.
        Throws<InvalidOperationException>(() =>
            Run(context, () => navigator.PushAsync<Named>()).GetAwaiter().GetResult()
        );
        context.Run(() => host.Event(NativeEventKind.ModalPresented, 0));
        dispatcher.Drain();
        context.Run(() => ModalNode(navigator).Event(NativeEventKind.ModalDetentChanged, 2));
        Require(detent == true && ModalNode(navigator).Options.SelectedDetent == 2);
        context.Run(() => ModalNode(navigator).Event(NativeEventKind.ModalDetentChanged, 7));
        Require(ModalNode(navigator).Options.SelectedDetent == 2);
        var modal = (Product)navigator.CurrentModal!;
        // A requested dismissal keeps the host mounted (presented = false) until confirmed.
        var dismiss = Run(context, () => navigator.DismissAsync("saved"));
        Require(!ModalNode(navigator).Presented && !dismiss.IsCompleted && !modal.Disposed);
        context.Run(() => ModalNode(navigator).Event(NativeEventKind.ModalDismissed, 0));
        Pump(dismiss, dispatcher);
        Pump(result, dispatcher);
        Require(
            dismiss.Result
                && result.Result == "saved"
                && modal.Disposed
                && navigator.ModalCount == 0
        );
        // An interactive dismissal completes with default.
        var swiped = Run(
            context,
            () =>
                navigator.PresentAsync<Named, string>(
                    new ModalOptions { Style = ModalPresentationStyle.FullScreen }
                )
        );
        context.Run(() => ModalNode(navigator).Event(NativeEventKind.ModalPresented, 0));
        dispatcher.Drain();
        context.Run(() => ModalNode(navigator).Event(NativeEventKind.ModalDismissed, 0));
        Pump(swiped, dispatcher);
        Require(swiped.Result is null && navigator.ModalCount == 0);
        // Guarded dismissal: refused, then accepted.
        bool allow = false;
        int asked = 0;
        var guarded = Run(
            context,
            () =>
                navigator.PresentAsync<Named, string>(
                    new ModalOptions
                    {
                        CanDismiss = () =>
                        {
                            asked++;
                            return ValueTask.FromResult(allow);
                        },
                    }
                )
        );
        Require(ModalNode(navigator).Options.CanDismiss is not null);
        context.Run(() => ModalNode(navigator).Event(NativeEventKind.ModalPresented, 0));
        dispatcher.Drain();
        context.Run(() => ModalNode(navigator).Event(NativeEventKind.ModalDismissRequested, 0));
        dispatcher.Drain();
        Require(asked == 1 && navigator.ModalCount == 1 && ModalNode(navigator).Presented);
        allow = true;
        context.Run(() => ModalNode(navigator).Event(NativeEventKind.ModalDismissRequested, 0));
        dispatcher.Drain();
        Require(asked == 2 && !ModalNode(navigator).Presented);
        context.Run(() => ModalNode(navigator).Event(NativeEventKind.ModalDismissed, 0));
        Pump(guarded, dispatcher);
        Require(guarded.Result is null && navigator.ModalCount == 0);
        // Disposal completes pending presentations with default.
        var open = Run(context, () => navigator.PresentAsync<Named, string>());
        context.Run(() => ModalNode(navigator).Event(NativeEventKind.ModalPresented, 0));
        dispatcher.Drain();
        Pump(Run(context, () => navigator.DisposeAsync().AsTask()), dispatcher);
        Pump(open, dispatcher);
        Require(open.Result is null);
        Throws<ArgumentOutOfRangeException>(() => new ModalOptions { Detents = [] }.Validate());
        Throws<ArgumentOutOfRangeException>(() =>
            new ModalOptions { SelectedDetent = 1 }.Validate()
        );
        Throws<ArgumentOutOfRangeException>(() =>
            new ModalOptions { Detents = [SheetDetent.Fixed(-1)] }.Validate()
        );
        Throws<ArgumentOutOfRangeException>(() =>
            new ModalOptions { Detents = [new SheetDetent(SheetDetentKind.Medium, 3)] }.Validate()
        );
        services.Dispose();
    }

    private static void ModalConfirmationTimeout()
    {
        var (navigator, dispatcher, context, services) = Create(
            native: true,
            TimeSpan.FromMilliseconds(30)
        );
        Pump(Run(context, () => navigator.PushAsync<Home>()), dispatcher);
        var result = Run(context, () => navigator.PresentAsync<Named, int>());
        // Neither presentation nor dismissal is ever confirmed by the platform.
        var settle = DateTime.UtcNow.AddMilliseconds(150);
        while (DateTime.UtcNow < settle)
        {
            dispatcher.Drain();
            Thread.Sleep(2);
        }
        Pump(Run(context, () => navigator.DismissAsync(5)), dispatcher);
        Pump(result, dispatcher);
        Require(result.Result == 5 && navigator.ModalCount == 0);
        Pump(Run(context, () => navigator.DisposeAsync().AsTask()), dispatcher);
        services.Dispose();
    }

    private static void ComposedModals()
    {
        var (navigator, dispatcher, context, services) = Create(native: false);
        Pump(Run(context, () => navigator.PushAsync<Home>()), dispatcher);
        var result = Run(
            context,
            () =>
                navigator.PresentAsync<Named, string>(
                    new ModalOptions { Detents = [SheetDetent.Medium] }
                )
        );
        // Without native presentation there is no confirmation round trip.
        var tree = (VStack)
            navigator.BuildPresentation(new BuildContext(new BuildContext.Lifetime()));
        Require(tree.Children.Count == 2 && navigator.ModalCount == 1);
        Pump(Run(context, () => navigator.MaybeDismissAsync()), dispatcher);
        Pump(result, dispatcher);
        Require(result.Result is null && navigator.ModalCount == 0);
        Pump(Run(context, () => navigator.DisposeAsync().AsTask()), dispatcher);
        services.Dispose();
    }

    private static void PopGuards()
    {
        var (navigator, dispatcher, context, services) = Create(native: true);
        NativeNavigationNode Presentation() =>
            (NativeNavigationNode)
                navigator.BuildPresentation(new BuildContext(new BuildContext.Lifetime()));
        Pump(Run(context, () => navigator.PushAsync<Guarded>()), dispatcher);
        // The root screen never intercepts the platform's own back behavior.
        Require(!Presentation().InterceptBack);
        var push = Run(context, () => navigator.PushAsync<Guarded>());
        context.Run(() => Presentation().Shown(2));
        Pump(push, dispatcher);
        var top = (Guarded)navigator.Current!;
        Require(Presentation().InterceptBack);
        // A native back attempt asks the guard; refusal keeps the page.
        context.Run(() => Presentation().BackRequested!());
        dispatcher.Drain();
        Require(top.Asked == 1 && navigator.Count == 2);
        top.Allow = true;
        context.Run(() => Presentation().BackRequested!());
        dispatcher.Drain();
        Require(top.Asked == 2 && Presentation().Depth == 1);
        context.Run(() => Presentation().Shown(1));
        dispatcher.Drain();
        Require(navigator.Count == 1 && top.Disposed);
        // ScreenOptions.PopGuard is reactive and also bypassed by PopAsync.
        var options = Run(context, () => navigator.PushAsync<OptionGuarded>());
        context.Run(() => Presentation().Shown(2));
        Pump(options, dispatcher);
        var guarded = (OptionGuarded)navigator.Current!;
        Require(Presentation().InterceptBack);
        guarded.Dirty.Value = false;
        Require(!Presentation().InterceptBack);
        guarded.Dirty.Value = true;
        Require(Presentation().InterceptBack);
        Require(!Run(context, () => navigator.MaybePopAsync()).GetAwaiter().GetResult());
        var pop = Run(context, () => navigator.PopAsync());
        context.Run(() => Presentation().Shown(1));
        Pump(pop, dispatcher);
        Require(pop.Result && navigator.Count == 1);
        Pump(Run(context, () => navigator.DisposeAsync().AsTask()), dispatcher);
        services.Dispose();
    }

    private static void HotReloadKeepsArguments()
    {
        var (navigator, dispatcher, context, services) = Create(native: false);
        Pump(Run(context, () => navigator.PushRouteAsync("/")), dispatcher);
        var result = Run(context, () => navigator.PushAsync<Product, string>(new ProductArgs(99)));
        var before = (Product)navigator.Current!;
        before.Data.Value = 5;
        before.Local.Value = 17;
        context.Run(() => navigator.ReloadScreens([typeof(Product)]));
        var after = (Product)navigator.Current!;
        Require(ReferenceEquals(before, after) && !after.Disposed && after.Local.Value == 17);
        Require(after.Args.Id == 99 && after.Route.GetArguments<ProductArgs>().Id == 99);
        // Scoped services (and their state) survive; the pending result is unaffected.
        Require(
            ReferenceEquals(before.Data, after.Data) && !result.IsCompleted && navigator.Count == 2
        );
        // Unrelated updates leave screens alone.
        context.Run(() => navigator.ReloadScreens([typeof(string)]));
        Require(ReferenceEquals(after, navigator.Current));
        Pump(Run(context, () => navigator.PopAsync("ok")), dispatcher);
        Pump(result, dispatcher);
        Require(result.Result == "ok");
        Pump(Run(context, () => navigator.DisposeAsync().AsTask()), dispatcher);
        services.Dispose();
    }

    private static void WireContract()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        Navigator? navigator = null;
        using var session = ApplicationSession.Start(
            () =>
            {
                var builder = DotNativeApplication.CreateBuilder();
                builder.Services.AddSingleton(new PresentationTarget(NativePlatform.IOS));
                builder.Services.AddDotNativeNavigation();
                builder.Services.AddScoped<Counter>();
                var app = builder.Build();
                navigator = app.Services.GetRequiredService<Navigator>();
                navigator.PushAsync<Home>().GetAwaiter().GetResult();
                app.Run<NavigationHost>();
            },
            dispatcher,
            native,
            320,
            600
        );
        dispatcher.Drain();
        var context = new DispatcherSynchronizationContext(dispatcher);
        var push = Run(context, () => navigator!.PushAsync<Guarded>());
        dispatcher.Drain();
        var nav = native.Nodes.Single(x => x.Value.Kind == 10);
        Require(nav.Value.BackInterception);
        session.Host.DispatchInput(nav.Key, NativeEventKind.NavigationShown, 2, "");
        Pump(push, dispatcher);
        var sheet = Run(
            context,
            () =>
                navigator!.PresentAsync<Named, string>(
                    new ModalOptions
                    {
                        Detents = [SheetDetent.Medium, SheetDetent.Fixed(300)],
                        SelectedDetent = 1,
                        DismissOnDrag = false,
                        CanDismiss = () => ValueTask.FromResult(true),
                    }
                )
        );
        dispatcher.Drain();
        var modal = native.Nodes.Single(x => x.Value.Kind == 17);
        var bytes = modal.Value.Modal;
        // style sheet; grabber | confirm | animated | presented; selected 1; two detents.
        Require(bytes[0] == 1 && bytes[1] == (1 | 4 | 8 | 16) && bytes[2] == 1 && bytes[3] == 2);
        Require(bytes[4] == 0 && bytes[9] == 2 && BitConverter.ToSingle(bytes, 10) == 300);
        Require(modal.Value.Children.Count == 1);
        var owner = native.Nodes.Single(x => x.Value.Children.Contains(modal.Key));
        Require(owner.Value.Kind == 11);
        session.Host.DispatchInput(modal.Key, NativeEventKind.ModalPresented, 0, "");
        dispatcher.Drain();
        Require(navigator!.ModalCount == 1);
        // Dismissal sends presented = 0 before the host is deleted.
        var dismiss = Run(context, () => navigator.DismissAsync("done"));
        dispatcher.Drain();
        Require((native.Nodes[modal.Key].Modal[1] & 16) == 0);
        session.Host.DispatchInput(modal.Key, NativeEventKind.ModalDismissed, 0, "");
        Pump(dismiss, dispatcher);
        Pump(sheet, dispatcher);
        dispatcher.Drain();
        Require(sheet.Result == "done" && !native.Nodes.ContainsKey(modal.Key));
        // Wire writer validates before touching the buffer.
        var buffer = new CommandBuffer();
        Throws<ArgumentOutOfRangeException>(() =>
            buffer.SetModal(1, new ModalOptions { Detents = [] }, true)
        );
        Require(buffer.IsEmpty);
        Pump(session.DisposeAsync().AsTask(), dispatcher);
    }

    private static void Pump(Task task, Dispatcher dispatcher)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            dispatcher.Drain();
            Thread.Sleep(1);
        }
        if (!task.IsCompleted)
            throw new Exception("Navigation timed out.");
        task.GetAwaiter().GetResult();
    }

    private static void Throws<T>(Action action)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    private static void Require(bool condition)
    {
        if (!condition)
            throw new Exception("Navigation completeness assertion failed.");
    }

    public sealed record ProductArgs(int Id);

    public sealed class Counter
    {
        public int Value;
    }

    public sealed class Home : Component
    {
        public override Element Build() => new Text("Home");
    }

    public sealed class Product(ProductArgs args, RouteContext route, Counter data)
        : Component,
            IDisposable
    {
        public ProductArgs Args { get; } = args;
        public RouteContext Route { get; } = route;
        public Counter Data { get; } = data;
        public State<int> Local { get; } = new(0);
        public bool Disposed;

        public override Element Build() => new Text($"Product {Args.Id}");

        public void Dispose() => Disposed = true;
    }

    public sealed class Reviews(RouteContext route) : Component
    {
        public RouteContext Route { get; } = route;

        public override Element Build() => new Text("Reviews");
    }

    public sealed class Named(RouteContext route) : Component
    {
        public RouteContext Route { get; } = route;

        public override Element Build() => new Text("Named");
    }

    public sealed class Guarded : Component, IPopGuard, IDisposable
    {
        public bool Allow;
        public int Asked;
        public bool Disposed;

        public override Element Build() => new Text("Guarded");

        public ValueTask<bool> CanPopAsync()
        {
            Asked++;
            return ValueTask.FromResult(Allow);
        }

        public void Dispose() => Disposed = true;
    }

    public sealed class OptionGuarded : Component, INavigationScreen
    {
        public State<bool> Dirty { get; } = new(true);

        public override Element Build() => new Text("Editor");

        public ScreenOptions BuildOptions(BuildContext context) =>
            new()
            {
                Title = "Editor",
                PopGuard = Dirty.Value ? () => ValueTask.FromResult(false) : null,
            };
    }
}
