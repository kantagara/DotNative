using DotNative;
using FaliNamIgrac;

// The same application route composition is shared by headless and desktop checks.
// Only service dependencies are substituted; screen code and routing remain original.
sealed class ApplicationPreview : IDisposable
{
    public Fixture Fixture { get; } = new();
    public UiContext Ui { get; }
    public AppRoutes Routes { get; }
    public ICommandTransport Transport { get; }
    public RenderHost Host { get; }
    private (float, float) size;

    public ApplicationPreview(ICommandTransport transport)
    {
        Transport = transport;
        Ui = Fixture.Ui(NativePlatform.IOS, FniTheme.Light);
        Fixture.Presentation.CurrentScreen.Value = ApplicationScreen.Login;
        Ui.LoginAnimation.SnapTo(1);
        var onboarding = new OnboardingController(
            Fixture.Dispatcher,
            new FakeProfile(),
            new FakePlaces(),
            Fixture.Registration,
            Fixture.Api
        );
        Routes = new(
            Ui,
            Fixture.Session,
            Fixture.Catalog,
            Fixture.Login,
            Fixture.Form,
            onboarding,
            Fixture.Recovery,
            new FakeAccount(),
            new FakeChat()
        );
        Fixture.Router.Attach(
            Routes.Host,
            () => Ui.LoginAnimation.SnapTo(1),
            () => Task.CompletedTask
        );
        Host = new(new Root(Routes.Gates), Fixture.Dispatcher, transport);
    }

    public void Frame(float width, float height)
    {
        if (size != (width, height))
        {
            size = (width, height);
            Fixture.Presentation.Dimensions.Value = (width, height);
            Host.SetViewport(width, height);
            Host.RenderNow();
        }
        Fixture.Dispatcher.Drain();
    }

    public void Settle()
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        do
        {
            Fixture.Dispatcher.Drain();
            if (!Routes.Host.Transitioning)
                return;
            Thread.Sleep(5);
        } while (DateTime.UtcNow < deadline);
        throw new TimeoutException("Application route did not settle.");
    }

    public void Dispose()
    {
        Host.Dispose();
        Ui.Lifetime.Cancel();
        Routes.Dispose();
        Ui.Dispose();
        Fixture.Dispose();
    }

    private sealed class Root(Element child) : Component
    {
        public override Element Build() => new Theme(FniTheme.Light, child);
    }
}
