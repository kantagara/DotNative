//! Foundation locale reports for AppKit and UIKit. Reports once at
//! initialization and again on `NSCurrentLocaleDidChangeNotification`.
use objc2::{
    class, define_class, msg_send, rc::Retained, runtime::AnyObject, sel, MainThreadMarker,
    MainThreadOnly,
};
use objc2_foundation::{NSArray, NSString};
use std::cell::RefCell;

define_class!(
    #[unsafe(super(objc2_foundation::NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeLocaleObserver"]
    struct LocaleObserver;
    impl LocaleObserver {
        #[unsafe(method(localeChanged:))]
        fn changed(&self, _notification: &AnyObject) {
            report();
        }
    }
);

thread_local! { static OBSERVER: RefCell<Option<Retained<LocaleObserver>>> = const { RefCell::new(None) }; }

/// NSLocaleLanguageDirectionRightToLeft.
const RIGHT_TO_LEFT: isize = 2;

/// Reads `NSLocale.currentLocale` and `NSLocale.preferredLanguages`.
pub(crate) fn report() {
    let locale_class = class!(NSLocale);
    let current: Option<Retained<AnyObject>> = unsafe { msg_send![locale_class, currentLocale] };
    let Some(current) = current else {
        return;
    };
    let identifier: Option<Retained<NSString>> = unsafe { msg_send![&current, localeIdentifier] };
    let Some(identifier) = identifier else {
        return;
    };
    let preferred: Option<Retained<NSArray<NSString>>> =
        unsafe { msg_send![locale_class, preferredLanguages] };
    let preferred: Vec<String> = preferred
        .map(|list| list.iter().map(|tag| tag.to_string()).collect())
        .unwrap_or_default();
    let language = preferred
        .first()
        .map(|tag| NSString::from_str(tag))
        .unwrap_or_else(|| identifier.clone());
    let direction: isize =
        unsafe { msg_send![locale_class, characterDirectionForLanguage: &*language] };
    crate::locale::publish(
        &identifier.to_string(),
        preferred.iter().map(String::as_str),
        Some(direction == RIGHT_TO_LEFT),
    );
}

/// Installs the process-lifetime observer once and reports the current locale.
pub(crate) fn observe(mtm: MainThreadMarker) {
    OBSERVER.with(|slot| {
        let mut slot = slot.borrow_mut();
        if slot.is_none() {
            let observer: Retained<LocaleObserver> =
                unsafe { msg_send![LocaleObserver::alloc(mtm), init] };
            let center: Retained<AnyObject> =
                unsafe { msg_send![class!(NSNotificationCenter), defaultCenter] };
            // NSCurrentLocaleDidChangeNotification's value.
            let name = NSString::from_str("kCFLocaleCurrentLocaleDidChangeNotification");
            let nothing: Option<&AnyObject> = None;
            unsafe {
                let _: () = msg_send![
                    &center,
                    addObserver: &*observer,
                    selector: sel!(localeChanged:),
                    name: &*name,
                    object: nothing
                ];
            }
            *slot = Some(observer);
        }
    });
    report();
}
