// Shared single-window adapter. The controller owns rendering; the scene owns
// its window and forwards lifecycle/activation to the existing application delegate.
@interface DotNativeSceneDelegate : UIResponder <UIWindowSceneDelegate>
@property(nonatomic, strong) UIWindow *window;
@property(nonatomic, strong) UISceneConnectionOptions *pendingActivation;
@end
@implementation DotNativeSceneDelegate
- (void)scene:(UIScene *)scene willConnectToSession:(UISceneSession *)session options:(UISceneConnectionOptions *)options {
    if (![scene isKindOfClass:UIWindowScene.class]) return;
    self.window = [[UIWindow alloc] initWithWindowScene:(UIWindowScene *)scene];
    self.window.rootViewController = [NSClassFromString(@"DotNativeController") new];
    [(NSObject *)UIApplication.sharedApplication.delegate setValue:self.window forKey:@"window"];
    self.pendingActivation = options;
    [self.window makeKeyAndVisible];
}
- (void)sceneDidBecomeActive:(UIScene *)scene {
    [UIApplication.sharedApplication.delegate applicationDidBecomeActive:UIApplication.sharedApplication];
    if (self.pendingActivation) {
        [self scene:scene openURLContexts:self.pendingActivation.URLContexts];
        for (NSUserActivity *activity in self.pendingActivation.userActivities) [self scene:scene continueUserActivity:activity];
        self.pendingActivation = nil;
    }
}
- (void)sceneWillResignActive:(UIScene *)scene {
    [UIApplication.sharedApplication.delegate applicationWillResignActive:UIApplication.sharedApplication];
}
- (void)sceneDidEnterBackground:(UIScene *)scene {
    [UIApplication.sharedApplication.delegate applicationDidEnterBackground:UIApplication.sharedApplication];
}
- (void)sceneWillEnterForeground:(UIScene *)scene {
    [UIApplication.sharedApplication.delegate applicationWillEnterForeground:UIApplication.sharedApplication];
}
- (void)scene:(UIScene *)scene openURLContexts:(NSSet<UIOpenURLContext *> *)contexts {
    for (UIOpenURLContext *context in contexts)
        [UIApplication.sharedApplication.delegate application:UIApplication.sharedApplication openURL:context.URL options:@{}];
}
- (void)scene:(UIScene *)scene continueUserActivity:(NSUserActivity *)activity {
    [UIApplication.sharedApplication.delegate application:UIApplication.sharedApplication continueUserActivity:activity restorationHandler:^(NSArray *objects) {}];
}
- (void)sceneDidDisconnect:(UIScene *)scene {
    [UIApplication.sharedApplication.delegate applicationWillTerminate:UIApplication.sharedApplication];
    self.window = nil;
    [(NSObject *)UIApplication.sharedApplication.delegate setValue:nil forKey:@"window"];
}
@end
static UISceneConfiguration *DotNativeSceneConfiguration(UISceneSession *session) {
    UISceneConfiguration *configuration = [[UISceneConfiguration alloc] initWithName:@"DotNative" sessionRole:session.role];
    configuration.delegateClass = DotNativeSceneDelegate.class;
    return configuration;
}
