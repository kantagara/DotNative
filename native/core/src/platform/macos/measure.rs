use super::*;

pub(super) struct NativeMeasurer {
    pub(super) radio: Option<Retained<NSButton>>,
    pub(super) field: Option<Retained<NSTextField>>,
    pub(super) multiline: Option<Retained<NSTextField>>,
    pub(super) segments: Option<Retained<objc2_app_kit::NSControl>>,
    pub(super) toggle: Option<Retained<NSSwitch>>,
    pub(super) slider: Option<Retained<NSSlider>>,
    pub(super) mtm: MainThreadMarker,
    pub(super) labels: Prototypes<NSTextField>,
    pub(super) buttons: Prototypes<NSButton>,
}
impl Measure for NativeMeasurer {
    fn adaptive_measure_cache(&self) -> bool {
        true
    }
    fn width_only_text_measurement(&self) -> bool {
        // Both cell types use cellSizeForBounds at the requested width and 1e9 height.
        true
    }
    fn validate_style(&self, node: &Node) -> Result<()> {
        // Unsupported presentation features degrade; only real protocol or
        // asset errors (e.g. font registration) reject the transaction.
        if node.kind == Kind::BottomNavigationBar {
            sf_symbols::warn_once("macos:bottom-navigation", || {
                "BottomNavigationBar has no AppKit equivalent; rendering it as a segmented control"
                    .into()
            });
        }
        crate::platform::apple::fonts::register(node)
    }
    fn measure(
        &mut self,
        n: &Node,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        self.measure_content(n, 0, known, available)
    }
    fn measure_content(
        &mut self,
        n: &Node,
        content: u64,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        let mtm = self.mtm;
        autoreleasepool(|_| {
            if let Some(size) = controls::measure(n, known, mtm) {
                return Ok(size);
            }
            // The window owns the toolbar; its marker consumes no content space.
            if n.kind == Kind::PlatformView {
                return Ok(Size {
                    width: known.width.unwrap_or(0.),
                    height: known.height.unwrap_or(0.),
                });
            }
            if n.kind == Kind::NavigationHeader {
                return Ok(Size {
                    width: known.width.unwrap_or(0.),
                    height: 0.,
                });
            }
            if matches!(n.kind, Kind::Image | Kind::Icon) {
                let size = decoded_image(n)?.size();
                return Ok(Size {
                    width: known.width.unwrap_or(size.width as f32),
                    height: known.height.unwrap_or(size.height as f32),
                });
            }
            if n.kind == Kind::BottomNavigationBar {
                let view = self
                    .segments
                    .get_or_insert_with(|| NativeSegments::make(0, mtm));
                configure_segments(view, n);
                let size = view.fittingSize();
                let width = match available.width {
                    AvailableSpace::Definite(v) => v.max(size.width as f32),
                    _ => size.width as f32,
                };
                return Ok(Size {
                    width: known.width.unwrap_or(width.ceil()),
                    height: known.height.unwrap_or((size.height as f32).ceil()),
                });
            }
            if n.kind == Kind::Switch {
                let view = self.toggle.get_or_insert_with(|| {
                    NSSwitch::initWithFrame(NSSwitch::alloc(mtm), CGRect::ZERO)
                });
                let size = view.fittingSize();
                return Ok(Size {
                    width: known.width.unwrap_or((size.width as f32).ceil()),
                    height: known.height.unwrap_or((size.height as f32).ceil()),
                });
            }
            if n.kind == Kind::Slider {
                let view = self.slider.get_or_insert_with(|| {
                    NSSlider::initWithFrame(
                        NSSlider::alloc(mtm),
                        CGRect::new(CGPoint::ZERO, CGSize::new(120., 0.)),
                    )
                });
                let size = view.fittingSize();
                return Ok(Size {
                    width: known.width.unwrap_or((size.width.max(120.) as f32).ceil()),
                    height: known.height.unwrap_or((size.height as f32).ceil()),
                });
            }
            let mut minimum = CGSize::ZERO;
            let cell = match n.kind {
                Kind::RadioButton => {
                    let radio = self.radio.get_or_insert_with(|| NativeRadio::make(0, mtm));
                    configure_radio(radio, n);
                    radio.cell()
                }
                Kind::TextField if n.text_input.multiline() => {
                    // A wrapping NSTextField cell approximates NSTextView metrics
                    // (zero inset, zero line-fragment padding) without a text system.
                    let field = self.multiline.get_or_insert_with(|| {
                        NSTextField::initWithFrame(NSTextField::alloc(mtm), CGRect::ZERO)
                    });
                    let mut measured = n.clone();
                    if measured.text.is_empty() {
                        measured.text = n.control.placeholder.clone();
                    }
                    configure_field(field, &measured, None);
                    field.setUsesSingleLineMode(false);
                    field.setMaximumNumberOfLines(n.typography.max_lines.max(0) as isize);
                    field.setLineBreakMode(NSLineBreakMode::ByWordWrapping);
                    let cell = field.cell();
                    if let Some(cell) = &cell {
                        cell.setWraps(true);
                        cell.setScrollable(false);
                    }
                    minimum = CGSize::new(120., 64.);
                    cell
                }
                Kind::TextField => {
                    let field = self.field.get_or_insert_with(|| {
                        NSTextField::initWithFrame(NSTextField::alloc(mtm), CGRect::ZERO)
                    });
                    configure_field(field, n, None);
                    field.cell()
                }
                // A prototype stays configured for the content the engine
                // names, so only the first question about it configures one.
                Kind::Text => self
                    .labels
                    .configured(content, || label(mtm), |view| configure_label(view, n))
                    .cell(),
                Kind::Button => self
                    .buttons
                    .configured(
                        content,
                        || NSButton::initWithFrame(NSButton::alloc(mtm), CGRect::ZERO),
                        |view| configure_button(view, n),
                    )
                    .cell(),
                _ => return Err(Error::Measurement("container measure")),
            }
            .ok_or(Error::Measurement("missing AppKit cell"))?;
            let width = known.width.map(f64::from).unwrap_or(match available.width {
                AvailableSpace::Definite(v) => v.max(0.) as f64,
                AvailableSpace::MinContent => 0.,
                AvailableSpace::MaxContent => 1e9,
            });
            let size = cell.cellSizeForBounds(CGRect::new(CGPoint::ZERO, CGSize::new(width, 1e9)));
            // AppKit returns fractional points; rounding down through f32 can
            // truncate the last glyph or line, so measured text is ceiled.
            Ok(Size {
                width: known
                    .width
                    .unwrap_or((size.width.max(minimum.width) as f32).ceil()),
                height: known
                    .height
                    .unwrap_or((size.height.max(minimum.height) as f32).ceil()),
            })
        })
    }
}
