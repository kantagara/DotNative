# DotNative website

Serve the static files from the repository root with
`python3 web/serve.py`.
Open http://127.0.0.1:4187. The interactive counter is a JavaScript preview
of the adjacent C# component. The Rust excerpt comes from
`native/core/src/engine/build.rs`.

The theme follows the OS until a visitor toggles it.

The template version and release link follow the release commit through
`scripts/check-versions.py --set`. Deploy again after a release.

## Guides

`web/guides` holds the text of the eight guide pages. `web/build_guides.py`
adds the shared header, metadata, links and the footer of the homepage and writes
the pages, `sitemap.xml` and `robots.txt` to `public/`. Run it after a change to
a guide or to the homepage footer. `web/deploy.sh` stops when a page is out of date.
The guides use `public/guides.css`; the homepage uses `public/site.css`.
The measurements they cite are in `public/benchmarks/`.

## Azure Static Web Apps

Use an isolated Free app. From an authenticated Azure CLI session, check
`az account show` and install the Static Web Apps CLI with
`npm install -g @azure/static-web-apps-cli@2.1.0`. Provision once in your chosen subscription.

```sh
export DOTNATIVE_TENANT_ID='<personal tenant UUID>'
export DOTNATIVE_SUBSCRIPTION_ID='<personal subscription UUID>'
export AZURE_RESOURCE_GROUP=rg-dotnative-web
export AZURE_APP_NAME=dotnative-web
(source web/azure-target.sh &&
az group create --subscription "$DOTNATIVE_SUBSCRIPTION_ID" -n "$AZURE_RESOURCE_GROUP" -l westeurope &&
az staticwebapp create --subscription "$DOTNATIVE_SUBSCRIPTION_ID" -n "$AZURE_APP_NAME" -g "$AZURE_RESOURCE_GROUP" -l westeurope --sku Free)
```

To publish an update, run `web/deploy.sh` with the same variables.
To pin both scripts to one subscription locally, put the two DOTNATIVE IDs
in the ignored `web/.env.azure` file as plain KEY=UUID lines without quotes
or export. Conflicting environment IDs stop the scripts before any Azure call.
The script uploads `public/` and the managed function under `api/`. The script retrieves the deployment
token for that process. Keep shell tracing disabled and never commit a token.

## Assets

[Inter](public/inter-license.txt) is bundled under the SIL Open Font License.
Android, Apple, GitHub, iOS and Linux marks come from [Simple Icons](https://simpleicons.org/).
Product marks belong to their respective owners.

## Documentation

Mintlify publishes `mintlify/docs.json` and the MDX pages on `main` to
[docs.dotnative.dev](https://docs.dotnative.dev). Edit the guides in `docs/`
and the seven hand-written pages listed in `manual` in `scripts/build-docs.py`
at their source. The reference pages come from the compiled DotNative assembly.

From the repository root, run the following with the .NET SDK and Mintlify CLI installed.

```sh
python3 scripts/build-docs.py
python3 scripts/check-versions.py
cd mintlify
mint validate
mint broken-links
```

Review the generated diff before committing it with the source changes.

## Website analytics

Only dotnative.dev and www.dotnative.dev count traffic. Each document load
makes one empty POST to /api/view without credentials or a referrer. The
function returns 204. It stores no data. In Azure Monitor, select dotnative-web
and chart FunctionHits (Sum). Run web/views.sh for the last 24 hours.
This is an approximate count of JS-enabled loads, including reloads and bots,
not unique users. It assumes this is the only API endpoint.

For a rough daily estimate, take GA4 Total users and Views for the same
completed day, limited to the landing page. With Python 3.9+ run, for example,
`web/views.sh --day 2026-12-15 --ga4 80 100`. These are illustrative numbers.
The report multiplies Azure loads by the consenting sample's users per view.
It never identifies visitors who decline. It assumes similar reload rates
in both groups. Skip days with missing data, deployments, substantial bot
traffic or too few consenting visitors. The estimate is not a unique count.

The landing page loads Google Analytics 4 after opt-in. The footer lets visitors
change their choice. A missing or invalid ga4 meta tag disables the integration.
The GA4 Measurement ID is public. Never put an API secret in web/public.

In GA4 Realtime look for page_view, visit_github, visit_docs, view_install
and copy_install. The last event means a successful clipboard write. It does
not prove installation. Register platform_name and renderer as event-scoped
custom dimensions to break copies down by target platform and renderer.

## Redmi A3 benchmark

On the homepage, follow **Redmi A3 benchmark** and switch between **Scrolling** and
**New messages**. Each view compares the default main thread with the optional
Android app thread. Expand the CPU and memory comparison for the trade-off.
The figures come from [the RC7 measurements](../docs/android-app-thread.md#when-it-helps)
on one phone. They describe a separate chat workload, not the Tempo screenshots
or a benchmark running in the browser.

With the preview running and Playwright plus Chromium installed, run
`node tests/web/landing.cjs` from the repository root to check both scenarios
at phone, tablet and desktop widths. Set `CHROME` to use a local Chromium binary.

## Cove recording

Play the 16-second clip at the top of the page to see the native Android UI
on a physical Redmi A3. The silent recording shows a scripted local chat
with original pixel art. It preserves playback speed and crops Android's
system bars. The chat performance section reports a separate measured run.
The video loads on request. Tempo's platform screenshots remain available
under **Examples** after installation. See [the Cove guide](https://docs.dotnative.dev/cove) for the complete screen, artwork and scrolling exercise. The landing test checks playback, pause and screenshot
switching on desktop and mobile layouts.

The deploy script builds the [Cove ZIP](https://dotnative.dev/cove/Cove.zip)
from the RC7 template with an isolated template hive and the artwork and code
in `Samples/Cove`. It requires the .NET 10 SDK. Run `python3 web/package-cove.py`
to prepare the download for a local preview. Before publication on NuGet,
pass the matching template nupkg path to the packaging or deployment script.
Run `bash tests/web/cove-sample.sh` to extract and build the ZIP on Apple Silicon.
