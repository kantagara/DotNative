# Sourced by deploy.sh and views.sh. Never fall back to the CLI default account.
if [[ -n "${ZSH_VERSION:-}" ]]; then
    pin="${(%):-%x}"
else
    pin="${BASH_SOURCE[0]}"
fi
pin="$(dirname "$pin")/.env.azure"
if [[ -f "$pin" ]]; then
    tenant_pin=$(sed -n 's/^DOTNATIVE_TENANT_ID=//p' "$pin")
    subscription_pin=$(sed -n 's/^DOTNATIVE_SUBSCRIPTION_ID=//p' "$pin")
    if [[ "${DOTNATIVE_TENANT_ID:-$tenant_pin}" != "$tenant_pin" ||
          "${DOTNATIVE_SUBSCRIPTION_ID:-$subscription_pin}" != "$subscription_pin" ]]; then
        echo 'Azure target conflicts with web/.env.azure. Stopping.' >&2
        exit 1
    fi
    DOTNATIVE_TENANT_ID=$tenant_pin
    DOTNATIVE_SUBSCRIPTION_ID=$subscription_pin
fi
: "${DOTNATIVE_TENANT_ID:?Set the approved DotNative tenant UUID}"
: "${DOTNATIVE_SUBSCRIPTION_ID:?Set the approved DotNative subscription UUID}"
uuid='^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
if ! [[ "$DOTNATIVE_TENANT_ID" =~ $uuid && "$DOTNATIVE_SUBSCRIPTION_ID" =~ $uuid ]]; then
    echo 'Expected Azure tenant and subscription UUIDs.' >&2
    exit 1
fi
tenant=$(az account show --subscription "$DOTNATIVE_SUBSCRIPTION_ID" \
    --query "tenantId" -o tsv)
if [[ "$tenant" != "$DOTNATIVE_TENANT_ID" ]]; then
    echo 'Subscription belongs to a different tenant. Stopping.' >&2
    exit 1
fi
target=(--subscription "$DOTNATIVE_SUBSCRIPTION_ID"
    --name "${AZURE_APP_NAME:-dotnative-web}"
    --resource-group "${AZURE_RESOURCE_GROUP:-rg-dotnative-web}")
