
#!/usr/bin/env bash

set -euo pipefail

URL="${1:?Usage: $0 <Google Maps URL>}"
API_KEY="${GOOGLE_MAPS_API_KEY:?API key not configured}"

# Resolve Google Maps URL into a Place ID.
echo "Resolving Google Maps URL..." >&2

RESOLUTION=$(curl -fsS \
    -X POST \
    "https://mapstools.googleapis.com/v1:resolveMapsUrls" \
    -H "Content-Type: application/json" \
    -H "X-Goog-Api-Key: $API_KEY" \
    -d "$(jq -n --arg url "$URL" '{urls: [$url]}')")

PLACE=$(echo "$RESOLUTION" | jq -r '.entities[0].place // empty')

if [[ -z "$PLACE" ]]; then
    echo "Unable to resolve Google Maps URL." >&2
    echo "$RESOLUTION" | jq .
    exit 1
fi

echo "Resolved: $PLACE" >&2

# Fields to retrieve from Google Places.
FIELDS=(
    id
    displayName
    formattedAddress
    addressComponents
    location
    types
    primaryType
    primaryTypeDisplayName
    businessStatus
    websiteUri
    nationalPhoneNumber
    internationalPhoneNumber
    regularOpeningHours
    googleMapsUri
    rating
    userRatingCount
    priceLevel
)

FIELD_MASK=$(IFS=,; echo "${FIELDS[*]}")

# Retrieve business information.
echo "Retrieving place details..." >&2

curl -fsS \
    "https://places.googleapis.com/v1/$PLACE" \
    -H "X-Goog-Api-Key: $API_KEY" \
    -H "X-Goog-FieldMask: $FIELD_MASK" \
    | jq .
