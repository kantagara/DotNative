//! Native leaf measurement with detached, reusable UIKit prototypes.
//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::*;
pub struct NativeMeasurer {
    radio: Option<Retained<NativeRadio>>,
    field: Option<Retained<UITextField>>,
    multiline: Option<Retained<text_input::NativeTextView>>,
    toggle: Option<Retained<UISwitch>>,
    slider: Option<Retained<UISlider>>,
    tabs: Option<Retained<bottom_navigation::NativeTabBar>>,
    host: Retained<UIView>,
    mtm: MainThreadMarker,
    labels: Prototypes<UILabel>,
    buttons: Prototypes<UIButton>,
}
impl NativeMeasurer {
    pub fn new(mtm: MainThreadMarker, host: Retained<UIView>) -> Self {
        Self {
            host,
            radio: None,
            field: None,
            multiline: None,
            toggle: None,
            slider: None,
            tabs: None,
            mtm,
            labels: Prototypes::default(),
            buttons: Prototypes::default(),
        }
    }
}
impl Measure for NativeMeasurer {
    fn adaptive_measure_cache(&self) -> bool {
        // Every cached content pins a whole Node. Keep the working set of the
        // current tree, not thousands of departed feed rows.
        true
    }
    fn bottom_safe_area(&self) -> f32 {
        self.host.safeAreaInsets().bottom as f32
    }
    fn validate_style(&self, node: &Node) -> Result<()> {
        // Unsupported presentation features degrade; only real protocol or
        // asset errors (e.g. font registration) reject the transaction.
        if node.kind == Kind::DesktopNavigation {
            sf_symbols::warn_once("ios:desktop-navigation", || {
                "DesktopNavigation has no UIKit sidebar; rendering only its content".into()
            });
        }
        crate::platform::apple::fonts::register(node)
    }
    fn navigation_bar_height(&mut self, width: f32) -> f32 {
        navigation::bar_height(width, self.mtm)
    }
    fn measure(
        &mut self,
        node: &Node,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        self.measure_content(node, 0, known, available)
    }
    fn measure_content(
        &mut self,
        node: &Node,
        content: u64,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        let mtm = self.mtm;
        autoreleasepool(|_| {
            let constraint = CGSize::new(
                axis(known.width, available.width),
                axis(known.height, available.height),
            );
            let measured = match node.kind {
                // A prototype stays configured for the content the engine
                // names, so only the first question about it configures one.
                Kind::Text => self
                    .labels
                    .configured(
                        content,
                        || UILabel::initWithFrame(UILabel::alloc(mtm), CGRect::ZERO),
                        |label| configure_label(label, node),
                    )
                    .sizeThatFits(constraint),
                Kind::Button => self
                    .buttons
                    .configured(
                        content,
                        || UIButton::buttonWithType(UIButtonType::Custom, mtm),
                        |button| configure_button(button, node, [0.; 4]),
                    )
                    .sizeThatFits(constraint),
                Kind::TextField if node.text_input.multiline() => {
                    let field = self
                        .multiline
                        .get_or_insert_with(|| text_input::NativeTextView::new(0, mtm));
                    text_input::configure(field, node, None);
                    let size = field.sizeThatFits(constraint);
                    CGSize::new(size.width.max(120.), size.height.max(64.))
                }
                Kind::TextField => {
                    let field = self.field.get_or_insert_with(|| {
                        UITextField::initWithFrame(UITextField::alloc(mtm), CGRect::ZERO)
                    });
                    configure_field(field, node, None);
                    let size = field.sizeThatFits(constraint);
                    CGSize::new(size.width.max(120.), size.height.max(32.))
                }
                Kind::RadioButton => {
                    let radio = self.radio.get_or_insert_with(|| NativeRadio::new(0, mtm));
                    configure_radio(radio, node, [0.; 4]);
                    let size = radio.sizeThatFits(constraint);
                    CGSize::new(
                        size.width,
                        size.height.max(
                            (44. - (node.padding()[1] + node.padding()[3]) as CGFloat).max(0.),
                        ),
                    )
                }
                Kind::Switch => self
                    .toggle
                    .get_or_insert_with(|| {
                        UISwitch::initWithFrame(UISwitch::alloc(mtm), CGRect::ZERO)
                    })
                    .sizeThatFits(constraint),
                Kind::Slider => self
                    .slider
                    .get_or_insert_with(|| {
                        UISlider::initWithFrame(UISlider::alloc(mtm), CGRect::ZERO)
                    })
                    .sizeThatFits(CGSize::new(constraint.width.min(120.), constraint.height)),
                Kind::BottomNavigationBar => self
                    .tabs
                    .get_or_insert_with(|| bottom_navigation::NativeTabBar::new(0, mtm))
                    .sizeThatFits(constraint),
                // SAFETY: `decoded_image(node)?` is the live decoded UIImage and `size` is a plain
                //         getter.
                Kind::Image | Kind::Icon => unsafe { decoded_image(node)?.size() },
                Kind::PlatformView | Kind::WebView => CGSize::ZERO,
                Kind::Picker | Kind::DatePicker => controls::measure(node, constraint, mtm),
                Kind::VStack
                | Kind::DesktopNavigation
                | Kind::ScrollView
                | Kind::Navigation
                | Kind::NavigationPage
                | Kind::NavigationHeader
                | Kind::ModalHost => {
                    return Err(Error::Measurement(
                        "container requested native leaf measurement",
                    ))
                }
            };
            // UIKit returns fractional points; rounding down through f32 can
            // truncate the last glyph or line, so measured text is ceiled.
            let text_bearing = matches!(
                node.kind,
                Kind::Text | Kind::Button | Kind::TextField | Kind::RadioButton
            );
            let round = |v: CGFloat| {
                if text_bearing && v.is_finite() {
                    v.ceil() as f32
                } else {
                    v as f32
                }
            };
            let size = Size {
                width: known.width.unwrap_or(round(measured.width)),
                height: known.height.unwrap_or(round(measured.height)),
            };
            if !size.width.is_finite()
                || !size.height.is_finite()
                || size.width < 0.
                || size.height < 0.
            {
                return Err(Error::Measurement("UIKit returned an invalid size"));
            }
            Ok(size)
        })
    }
}
pub(super) fn axis(known: Option<f32>, available: AvailableSpace) -> CGFloat {
    if let Some(value) = known {
        return value as CGFloat;
    }
    match available {
        AvailableSpace::Definite(value) => value.max(0.) as CGFloat,
        AvailableSpace::MinContent => 0.,
        AvailableSpace::MaxContent => CGFloat::MAX,
    }
}
