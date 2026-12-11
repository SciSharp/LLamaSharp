#!/bin/bash
# Gets a short-lived nuget.org API key for this workflow run through Trusted Publishing (OIDC), and
# writes it to the step outputs for the push that follows. No long-lived API key is stored anywhere.
#
# How the key is obtained: GitHub mints a signed OIDC token for this job, and nuget.org's token endpoint
# exchanges it for an API key valid for one hour. nuget.org only does that for the nuget.org account that
# registered a Trusted Publishing policy matching this run (repository, workflow file and environment),
# and the request has to name that account. Policies can be registered by different accounts, so this
# script tries, in order:
#   1. every account in NUGET_PUBLISHERS, then
#   2. every current owner of PACKAGE_ID on nuget.org, looked up at run time,
# and keeps the first key that nuget.org confirms may publish PACKAGE_ID. A key can be issued and still
# be unable to publish: it only covers packages owned by the policy's owner (the account itself or an
# organization it belongs to), so each issued key is checked before it is used, without pushing anything.
#
# Environment:
#   NUGET_PUBLISHERS              Space-separated nuget.org user names (profile names, not e-mail
#                                 addresses) to try first, in order. Organization names cannot receive
#                                 keys: a policy that belongs to an organization is registered on the
#                                 profile of the member who created it, so list that person.
#   PACKAGE_ID                    The package whose owners are tried and that a key must be able to publish.
#   ACTIONS_ID_TOKEN_REQUEST_URL  Set by GitHub when the job has `permissions: id-token: write`.
#   ACTIONS_ID_TOKEN_REQUEST_TOKEN
#   GITHUB_OUTPUT                 The step output file. Receives `api-key` (masked) and `user`.
#   GITHUB_REPOSITORY             Optional, only quoted in the User-Agent and in error messages.
#
# Exit status: 0 when a key was written to GITHUB_OUTPUT, 1 when no account produced a usable key or
# GitHub would not issue an OIDC token. The key and the OIDC tokens are masked before anything else can
# print them, and the script never prints them itself.
set -euo pipefail

: "${PACKAGE_ID:?PACKAGE_ID must name the package to publish}"
: "${GITHUB_OUTPUT:?GITHUB_OUTPUT is set by GitHub Actions}"

# The token endpoint rejects requests without a User-Agent, so every request names this release job.
user_agent="LLamaSharp-release (+https://github.com/${GITHUB_REPOSITORY:-SciSharp/LLamaSharp})"
nuget_audience="https://www.nuget.org"
token_endpoint="https://www.nuget.org/api/v2/token"

# Each response body lands in this file, so a body holding a key never passes through a variable that
# could be echoed by accident. It is removed on every exit path.
body=$(mktemp)
trap 'rm -f "$body"' EXIT

# Performs one HTTP request with curl.
#   $@  curl arguments: options first, the URL last.
# Prints the HTTP status code ("000" when no response arrived, e.g. DNS or TCP failure) and writes the
# response body to "$body". Always returns 0: the caller decides what each status means, and `set -e`
# must not end the script on a refused request, because a refusal is how a wrong account shows.
http() {
  curl -sS --connect-timeout 10 --max-time 60 --retry 2 --retry-delay 3 \
    -A "$user_agent" -o "$body" -w '%{http_code}' "$@" || true
}

# --- Candidate accounts --------------------------------------------------------------------------------

candidates=()

# Appends each argument to `candidates` unless it is empty or already listed. nuget.org user names are
# case-insensitive, so duplicates are compared in lower case.
#   $@  nuget.org user names.
add_candidates() {
  local name existing
  for name in "$@"; do
    [ -n "$name" ] || continue
    for existing in "${candidates[@]}"; do
      [ "${existing,,}" = "${name,,}" ] && continue 2
    done
    candidates+=("$name")
  done
}

# Word splitting is intended: the variable is a space-separated list.
# shellcheck disable=SC2086
add_candidates ${NUGET_PUBLISHERS:-}

# The owners come from the search service named in nuget.org's service index, which is how NuGet clients
# find it, rather than from a hard-coded search host. A failed lookup only narrows the candidates to
# NUGET_PUBLISHERS, so it warns instead of failing the release.
owners=""
status=$(http "https://api.nuget.org/v3/index.json")
search_url=""
if [ "$status" = 200 ]; then
  search_url=$(jq -r '[.resources[] | select((."@type" // "") | startswith("SearchQueryService"))][0]."@id" // empty' "$body" 2>/dev/null || true)
fi
if [ -n "$search_url" ]; then
  status=$(http -G --data-urlencode "q=packageid:${PACKAGE_ID}" --data "prerelease=true" --data "semVerLevel=2.0.0" --data "take=1" "$search_url")
  if [ "$status" = 200 ]; then
    # `owners` is an array of names in current responses; older responses used a single string.
    owners=$(jq -r --arg id "$PACKAGE_ID" '
      .data[]? | select((.id | ascii_downcase) == ($id | ascii_downcase))
      | .owners | if type == "array" then .[] elif type == "string" then . else empty end' "$body" 2>/dev/null || true)
  fi
fi
if [ -z "$owners" ]; then
  echo "::warning::Could not look up the owners of $PACKAGE_ID on nuget.org; trying only: ${NUGET_PUBLISHERS:-(none)}."
fi
# Word splitting is intended: jq printed one owner name per line.
# shellcheck disable=SC2086
add_candidates $owners

if [ "${#candidates[@]}" -eq 0 ]; then
  echo "::error::No nuget.org account to try: NUGET_PUBLISHERS is empty and the owners of $PACKAGE_ID could not be looked up."
  exit 1
fi
echo "nuget.org accounts to try: ${candidates[*]}"

# The permission check needs an existing version of the package; any version works, because nuget.org
# checks ownership of the package as a whole. Without one, keys cannot be checked and the first issued
# key is used, as the push step does its own reporting.
latest=""
status=$(http "https://api.nuget.org/v3-flatcontainer/${PACKAGE_ID,,}/index.json")
if [ "$status" = 200 ]; then
  latest=$(jq -r '.versions[-1] // empty' "$body" 2>/dev/null || true)
fi

# --- Try each account ----------------------------------------------------------------------------------

if [ -z "${ACTIONS_ID_TOKEN_REQUEST_URL:-}" ] || [ -z "${ACTIONS_ID_TOKEN_REQUEST_TOKEN:-}" ]; then
  echo "::error::GitHub did not provide an OIDC token endpoint. The publishing job needs 'permissions: id-token: write'."
  exit 1
fi

chosen_user=""
chosen_key=""
fallback_user=""
fallback_key=""
report=()

for user in "${candidates[@]}"; do
  # A fresh GitHub token for every attempt: nuget.org accepts each token for one key only, and refuses a
  # token it has already exchanged.
  status=$(http -H "Authorization: bearer ${ACTIONS_ID_TOKEN_REQUEST_TOKEN}" \
    "${ACTIONS_ID_TOKEN_REQUEST_URL}&audience=$(jq -rn --arg a "$nuget_audience" '$a | @uri')")
  oidc_token=$(jq -r '.value // empty' "$body" 2>/dev/null || true)
  if [ "$status" != 200 ] || [ -z "$oidc_token" ]; then
    echo "::error::GitHub did not issue an OIDC token (HTTP $status). The publishing job needs 'permissions: id-token: write'."
    exit 1
  fi
  echo "::add-mask::$oidc_token"

  status=$(http -X POST \
    -H "Authorization: Bearer ${oidc_token}" \
    -H "Content-Type: application/json" \
    --data "$(jq -cn --arg u "$user" '{username: $u, tokenType: "ApiKey"}')" \
    "$token_endpoint")
  if [ "$status" != 200 ]; then
    # Expected for accounts without a matching policy (401) and for organizations (400).
    report+=("$user: no key (HTTP $status $(jq -r '.error // empty' "$body" 2>/dev/null || true))")
    continue
  fi
  key=$(jq -r '.apiKey // empty' "$body" 2>/dev/null || true)
  if [ -z "$key" ]; then
    report+=("$user: nuget.org answered 200 without a key")
    continue
  fi
  echo "::add-mask::$key"

  # verifykey runs the same owner and scope check as a push, without uploading or changing anything:
  # 200 means the key may push this package, 403 means it may not.
  if [ -n "$latest" ]; then
    status=$(http -H "X-NuGet-ApiKey: ${key}" "https://www.nuget.org/api/v2/verifykey/${PACKAGE_ID}/${latest}")
  else
    status="unchecked"
  fi
  case "$status" in
    200)
      chosen_user=$user
      chosen_key=$key
      break
      ;;
    403)
      report+=("$user: key issued, but it may not publish $PACKAGE_ID")
      ;;
    *)
      # The check itself failed (network, no version to check against, a nuget.org policy on the
      # account). The key is still valid, so the first such key is kept in case no other passes.
      report+=("$user: key issued, publish permission not confirmed ($status)")
      if [ -z "$fallback_key" ]; then
        fallback_user=$user
        fallback_key=$key
      fi
      ;;
  esac
done

if [ -z "$chosen_key" ] && [ -n "$fallback_key" ]; then
  echo "::warning::Could not confirm that any key may publish $PACKAGE_ID; publishing as $fallback_user."
  chosen_user=$fallback_user
  chosen_key=$fallback_key
fi

for line in "${report[@]}"; do
  echo "  $line"
done

if [ -z "$chosen_key" ]; then
  echo "::error::No nuget.org account produced a key that may publish $PACKAGE_ID. nuget.org issues a key only to the account that registered a Trusted Publishing policy for ${GITHUB_REPOSITORY:-this repository} (this workflow file and its environment), and the key may only publish packages owned by that account or by its organization."
  exit 1
fi

echo "Publishing as nuget.org user $chosen_user."
{
  echo "api-key=$chosen_key"
  echo "user=$chosen_user"
} >> "$GITHUB_OUTPUT"
