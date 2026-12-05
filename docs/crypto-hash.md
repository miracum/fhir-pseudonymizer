# Crypto-hash and keys

## Algorithm

By default, the `cryptoHash` method uses keyed HMAC-SHA256. Set `parameters.cryptoHashAlgorithm`
to `blake3` to use keyed [BLAKE3](https://github.com/BLAKE3-team/BLAKE3) instead, which is
considerably faster:

```yaml
fhirPathRules:
  - path: Resource.id
    method: cryptoHash
parameters:
  cryptoHashAlgorithm: blake3
```

This is opt-in and defaults to `hmacSha256` so that upgrading doesn't silently change the hash
values of an already-deployed config. BLAKE3's keyed mode requires an exact 32-byte key; since
`cryptoHashKey` can be longer than that, it's first compressed to 32 bytes using BLAKE3's key
derivation mode (with a fixed, application-specific context string), so any valid key value works
unchanged.

## Truncating the hash

When using the `cryptoHash` method on a value, the result is a hex-encoded string of 64
characters. You can truncate this to a specific maximum length using the `truncateToMaxLength`
setting. For example:

```yaml
fhirPathRules:
  - path: Resource.id
    method: cryptoHash
    truncateToMaxLength: 32
```

truncates the usually 64-character-long hash to the following:

```json
{
  "resourceType": "Patient",
  "id": "b43a73c44e6d5b57644b63d89ee90cbf"
}
```

## Outputting the hash as a UUID

Set `outputFormat: uuid` to replace the hex digest with a UUID built from the hash. This is useful
for elements whose consumers expect UUIDs, such as `urn:uuid:` identifiers or ids in systems that
require a UUID format:

```yaml
fhirPathRules:
  - path: Resource.id
    method: cryptoHash
    outputFormat: uuid
```

```json
{
  "resourceType": "Patient",
  "id": "098fe201-710c-856e-b3df-b56cb0c610a6"
}
```

The UUID is formed from the first 16 bytes of the hash, with the version and variant bits set
to make it a valid [RFC 9562](https://www.rfc-editor.org/rfc/rfc9562) version 8 (custom) UUID,
the version RFC 9562 uses for hash-based UUIDs in its own example. This leaves 122 bits of the
hash. Like the hex digest, the same input and key always give the same
UUID. Works with both `hmacSha256` and `blake3`, and with `transformWholeUri`, but not with
`truncateToMaxLength`: a config combining the two is rejected, since a truncated UUID isn't a
valid UUID anymore. The default is `outputFormat: hex`.

A `urn:uuid:` prefix is kept on `Reference.reference` elements, since only their id part is
hashed: `urn:uuid:9d9b8bed-7b79-7fa9-cea1-f133a6b4d551` becomes `urn:uuid:<hashed uuid>`. Other
elements, including `Identifier.value` and `Bundle.entry.fullUrl`, are hashed as a whole, so the
result is a bare UUID without the prefix.

## Hashing references and URIs

For `Reference.reference` elements and for `uri` elements whose value looks like a FHIR resource
URL (e.g. `Patient/123`, `http://example.com/fhir/Patient/123/_history/2` or
`Patient?identifier=http://example.com/sid|123`), `cryptoHash` hashes only the id part and keeps the
rest of the value:

```json
{ "system": "http://example.com/fhir/NamingSystem/test" }
```

becomes

```json
{ "system": "http://example.com/fhir/NamingSystem/b43a73c44e6d5b57644b63d89ee90cbf" }
```

This also happens for values that aren't actually references, like an identifier system whose URL
happens to contain a resource name such as `NamingSystem`. To hash the _entire_ value of such `uri`
elements instead, set `transformWholeUri`:

```yaml
fhirPathRules:
  - path: nodesByType('Identifier').system
    method: cryptoHash
    transformWholeUri: true
```

```json
{ "system": "b43a73c44e6d5b57644b63d89ee90cbfb43a73c44e6d5b57644b63d89ee90cbf" }
```

`transformWholeUri` only affects `uri` elements; `Reference.reference` elements
keep having only their id hashed. It can be combined with `truncateToMaxLength`.
The `pseudonymize` method supports the same setting: the whole `uri` value is then sent to the
pseudonymization service instead of just its id. The `encrypt` method always encrypts the entire
value and so needs no such setting.

## Key derivation

Instead of using `cryptoHashKey`/`encryptKey` directly (whether set via the `anonymization.yaml`
`parameters` section or the `Anonymization__CryptoHashKey`/`Anonymization__EncryptKey`
environment variables), each can be treated as its own HKDF
([RFC 5869](https://www.rfc-editor.org/rfc/rfc5869)) master key, from which the key actually used
is derived. This is enabled by setting a key derivation context - either statically via the
`Anonymization__KeyDerivationContext` environment variable, or per config via
`parameters.keyDerivationContext`, which takes precedence over the environment variable when both
are set:

```yaml
fhirVersion: R4
fhirPathRules:
  - path: Resource.id
    method: cryptoHash
parameters:
  # derives the key actually used from the Anonymization__CryptoHashKey master key
  keyDerivationContext: project-a
```

`cryptoHashKey` and `encryptKey` are derived independently of one another. The same (master key,
context) pair always derives the same key, while different contexts derived from the same master
key are cryptographically independent from one another - so a single master key per algorithm can
safely serve many projects/tenants/configs without provisioning and storing a separate key for
each.

## Generating keys

!!! warning

    `cryptoHashKey`/`Anonymization__CryptoHashKey` and `encryptKey`/`Anonymization__EncryptKey`
    should each be a randomly generated 32-byte (256-bit) secret. This matches the key size
    HMAC-SHA256 and AES-256 are designed for, whether used directly or as the HKDF master key
    when a key derivation context is set. Generate each of them with:

    ```sh
    openssl rand -hex 32
    ```

A configured `cryptoHashKey` or `encryptKey` - wherever it's set, and whether it's used directly
or as a master key - must be at least 32 bytes long (as UTF-8). Otherwise, the service fails to
start, or, for a config sent along with a request, rejects that request. Only the length is
checked, not how the key was generated, so still generate it as shown above.

Without a key derivation context, `encryptKey` is used as the AES-256 key as-is, so it must be in
one of these forms:

| Form                      | Generated with            | Used as the AES key                |
| ------------------------- | ------------------------- | ---------------------------------- |
| 64 hex characters         | `openssl rand -hex 32`    | the 32 bytes it decodes to         |
| 44 base64 characters      | `openssl rand -base64 32` | the 32 bytes it decodes to         |
| exactly 32 bytes as UTF-8 | `openssl rand -base64 24` | its UTF-8 bytes, for existing keys |

The last form used to be the only one accepted and keeps working, so values encrypted with such a
key can still be decrypted. Since it's made of printable characters, though, it can't carry the
full 256 bits of randomness an AES-256 key is meant to have: one generated with
`openssl rand -base64 24` has 192. That's far beyond what can be brute-forced today, but short of the
margin AES-256 is chosen for. Use one of the encoded forms for new keys. Switching an existing key to a new one means that values encrypted with the old one
can no longer be decrypted, so keep the old key for as long as data encrypted with it needs to be
re-identified.

A master key used with a key derivation context is never decoded: whatever it looks like, its
UTF-8 bytes are the HKDF input, so keys derived from it don't change.

If no key is set at all, a random one is generated on every start instead, so hashes won't be
the same, and encrypted values can't be decrypted, across restarts or replicas.
