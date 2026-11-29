# Security

## Deployment security model

The FHIR Pseudonymizer implicitly trusts its callers. Apart from `$re-identify` (and its
deprecated `$de-pseudonymize` alias), which requires a valid access token by default (see
[Authentication](de-identify.md#authentication)), none of its endpoints authenticate or
authorize requests. In particular, `$de-identify` accepts requests from anyone who can reach
the service.

It is up to administrators to restrict who can reach the service, for example by:

- deploying it behind an authenticating reverse proxy (e.g. oauth2-proxy or an API gateway),
- limiting network access to trusted clients only (e.g. Kubernetes `NetworkPolicy` resources),
- not exposing it publicly, e.g. via an Ingress, unless one of the above is in place.

## Risks of untrusted callers

Anyone who can send requests to `$de-identify` is able to:

1. **Exhaust CPU with expensive rules.** A request may carry its own anonymization config (see
   [Dynamic rules and config](dynamic-config.md)), whose FHIRPath expressions are evaluated as
   given. Expressions such as regular expressions prone to catastrophic backtracking in
   `matches()` can keep a CPU core busy for minutes with a single request.
2. **Use the server's keys as an oracle.** A request-supplied config is evaluated with the
   server's configured `CryptoHashKey` and `EncryptKey`. A caller can therefore compute the
   keyed hash of arbitrary values and brute-force crypto-hashed identifiers from a small value
   space, such as medical record numbers or birth dates, in data de-identified by this service.
3. **Create pseudonyms in arbitrary domains.** The target domain is controlled via the request
   (e.g. the `domain-prefix` setting or a request-supplied config), so a caller can create
   pseudonyms in any domain of the configured pseudonymization service (gPAS, Vfps, entici or
   MII) that the service's own credentials allow.
4. **Read internal error details.** Responses to failed requests include the exception message
   and stack trace, which may disclose internal details or values of the processed resource.

## Reporting a vulnerability

See the project's [security policy](https://github.com/miracum/fhir-pseudonymizer/security/policy).
