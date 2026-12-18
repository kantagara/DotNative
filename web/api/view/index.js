// Azure Monitor counts invocations. Do not log or persist request details.
module.exports = async function (context) {
    context.res = { status: 204, headers: { "Cache-Control": "no-store" } };
};
