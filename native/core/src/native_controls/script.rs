//! JavaScript string and script wrappers for web view adapters.

/// Encodes `value` as a JavaScript/JSON string literal.
pub fn js_string(value: &str) -> String {
    let mut out = String::with_capacity(value.len() + 2);
    out.push('"');
    for c in value.chars() {
        match c {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            '\u{2028}' => out.push_str("\\u2028"),
            '\u{2029}' => out.push_str("\\u2029"),
            c if (c as u32) < 0x20 => out.push_str(&format!("\\u{:04x}", c as u32)),
            c => out.push(c),
        }
    }
    out.push('"');
    out
}

/// Wraps a script so engines that return native objects (WebKit) produce the
/// same JSON text Android's `evaluateJavascript` reports. `undefined` → `null`.
pub fn json_script(script: &str) -> String {
    format!(
        "(function(){{var r=(0,eval)({});var j=JSON.stringify(r);return j===undefined?\"null\":j;}})()",
        js_string(script)
    )
}

/// Script that installs `window.<bridge>.postMessage(string)` on WebKit.
pub fn webkit_bridge_script(bridge: &str) -> String {
    format!(
        "(function(){{var h=window.webkit&&window.webkit.messageHandlers&&window.webkit.messageHandlers[{name}];if(!h)return;window[{name}]=Object.freeze({{postMessage:function(m){{h.postMessage(String(m));}}}});}})();",
        name = js_string(bridge)
    )
}
