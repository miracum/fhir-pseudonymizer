using System.Text;
using FhirPseudonymizer.Config;
using Microsoft.Health.Fhir.Anonymizer.Core;
using Microsoft.Health.Fhir.Anonymizer.Core.AnonymizerConfigurations;

namespace FhirPseudonymizer.Tests.Config;

public class KeyConfigurationTests
{
    private const string LongEncryptKey = TestKeys.EncryptKey + TestKeys.OtherEncryptKey;

    // These keys are public, so they must never be used for anything but tests.
    private const string HexEncryptKey =
        "3f8a1c9e5b7d2f4061a8c3e9b5d7f2041c6e8a3b5d9f7e2c4a6b8d0f1e3c5a79";

    // The same key, base64-encoded - the form `openssl rand -base64 32` outputs.
    private static readonly string Base64EncryptKey = Convert.ToBase64String(
        Convert.FromHexString(HexEncryptKey)
    );

    private const string ConfigWithoutKeys = """
        fhirVersion: R4
        fhirPathRules:
          - path: Resource.id
            method: cryptoHash
          - path: Patient.identifier.value
            method: encrypt
        """;

    private static string ConfigWithKey(string keyName, string key) =>
        $"""
            {ConfigWithoutKeys}
            parameters:
              {keyName}: "{key}"
            """;

    [Theory]
    [InlineData("cryptoHashKey", "fhir-pseudonymizer")]
    [InlineData("cryptoHashKey", "secret")]
    [InlineData("cryptoHashKey", "   ")]
    [InlineData("cryptoHashKey", "0123456789012345678901234567890")]
    // valid AES-128 and AES-192 key sizes, but shorter than 32 bytes
    [InlineData("encryptKey", "0123456789012345")]
    [InlineData("encryptKey", "fhir-pseudonymizer000000")]
    public void CreateFromYamlConfigString_WithKeyShorterThan32Bytes_ShouldThrow(
        string keyName,
        string key
    )
    {
        var act = () =>
            AnonymizerConfigurationManager.CreateFromYamlConfigString(ConfigWithKey(keyName, key));

        act.Should().Throw<AnonymizerConfigurationErrorsException>();
    }

    [Theory]
    [InlineData("cryptoHashKey", "01234567890123456789012345678901")]
    // 16 characters, but 32 bytes as UTF-8
    [InlineData("cryptoHashKey", "ääääääääääääääää")]
    [InlineData("cryptoHashKey", TestKeys.CryptoHashKey)]
    // `openssl rand -base64 32`
    [InlineData("cryptoHashKey", "NeuidQPrByE7Fh2SXhxrg/Q1yDyDaZkmQW4Q1RXVrHY=")]
    [InlineData("encryptKey", TestKeys.EncryptKey)]
    public void CreateFromYamlConfigString_WithKeyOfAtLeast32Bytes_ShouldNotThrow(
        string keyName,
        string key
    )
    {
        var act = () =>
            AnonymizerConfigurationManager.CreateFromYamlConfigString(ConfigWithKey(keyName, key));

        act.Should().NotThrow();
    }

    [Fact]
    public void CreateFromYamlConfigString_WithoutKeys_ShouldGenerateADifferentRandomKeyForEach()
    {
        var configManager = AnonymizerConfigurationManager.CreateFromYamlConfigString(
            ConfigWithoutKeys,
            new AnonymizationConfig()
        );

        var encryptKey = configManager.GetEncryptKeyBytes();
        encryptKey.Should().HaveCount(32);
        Convert
            .ToHexStringLower(encryptKey)
            .Should()
            .NotBe(configManager.GetParameterConfiguration().CryptoHashKey);
    }

    [Fact]
    public void CreateFromYamlConfigString_WithoutKeys_ShouldGenerateKeysWith256RandomBits()
    {
        var parameters = AnonymizerConfigurationManager
            .CreateFromYamlConfigString(ConfigWithoutKeys, new AnonymizationConfig())
            .GetParameterConfiguration();

        // 64 hex characters, not a GUID's 32 with only 122 random bits
        parameters.CryptoHashKey.Should().MatchRegex("^[0-9a-f]{64}$");
        parameters.EncryptKey.Should().MatchRegex("^[0-9a-f]{64}$");
    }

    [Theory]
    // `openssl rand -hex 32`
    [InlineData(HexEncryptKey)]
    [InlineData("8D2C7E1F0A3B4C5D6E7F8091A2B3C4D5E6F708192A3B4C5D6E7F8091A2B3C4D5")]
    public void GetEncryptKeyBytes_WithStaticHexEncryptKey_ShouldReturnTheDecodedKey(
        string encryptKey
    )
    {
        var configManager = AnonymizerConfigurationManager.CreateFromYamlConfigString(
            ConfigWithKey("encryptKey", encryptKey)
        );

        configManager.GetEncryptKeyBytes().Should().Equal(Convert.FromHexString(encryptKey));
    }

    [Fact]
    public void GetEncryptKeyBytes_WithStaticBase64EncryptKey_ShouldReturnTheDecodedKey()
    {
        var configManager = AnonymizerConfigurationManager.CreateFromYamlConfigString(
            ConfigWithKey("encryptKey", Base64EncryptKey)
        );

        Base64EncryptKey.Should().HaveLength(44);
        configManager.GetEncryptKeyBytes().Should().Equal(Convert.FromHexString(HexEncryptKey));
    }

    [Fact]
    public void GetEncryptKeyBytes_WithStatic32ByteEncryptKey_ShouldReturnItsUtf8Bytes()
    {
        // Existing keys must keep meaning the same AES key, or values they encrypted could no
        // longer be decrypted.
        var configManager = AnonymizerConfigurationManager.CreateFromYamlConfigString(
            ConfigWithKey("encryptKey", TestKeys.EncryptKey)
        );

        configManager
            .GetEncryptKeyBytes()
            .Should()
            .Equal(Encoding.UTF8.GetBytes(TestKeys.EncryptKey));
    }

    [Fact]
    public void GetEncryptKeyBytes_WithHexMasterKeyAndKeyDerivationContext_ShouldDeriveFromTheUndecodedKey()
    {
        // A master key is used as UTF-8, whatever it looks like: decoding it first would change
        // every key already derived from it.
        var configManager = AnonymizerConfigurationManager.CreateFromYamlConfigString(
            ConfigWithoutKeys,
            new AnonymizationConfig
            {
                EncryptKey = HexEncryptKey,
                KeyDerivationContext = "project-a",
            }
        );

        configManager
            .GetEncryptKeyBytes()
            .Should()
            .Equal(KeyDerivation.DeriveEncryptKey(HexEncryptKey, "project-a"));
    }

    [Theory]
    // 64 characters, but not hex
    [InlineData("zz8ff4c0e2d7a1b3f5e9c8d7b6a5f4e3d2c1b0a9f8e7d6c5b4a3f2e1d0c9b8a7")]
    // 44 characters, but not base64
    [InlineData("!wD8m1sVq3kZx7Jt0YbN4rPc6LfHu2Ea9GiKo5TnXyM=")]
    // 44 base64 characters, but only 31 bytes
    [InlineData("wD8m1sVq3kZx7Jt0YbN4rPc6LfHu2Ea9GiKo5TnXyA==")]
    // 33 bytes
    [InlineData("v4sAGVmJpw8jpParApxtdRTbtZA1Wb6TX")]
    public void CreateFromYamlConfigString_WithStaticEncryptKeyInNoAcceptedForm_ShouldThrowWithoutIncludingTheKey(
        string encryptKey
    )
    {
        var act = () =>
            AnonymizerConfigurationManager.CreateFromYamlConfigString(
                ConfigWithKey("encryptKey", encryptKey)
            );

        act.Should()
            .Throw<AnonymizerConfigurationErrorsException>()
            .Which.Message.Should()
            .NotContain(encryptKey);
    }

    [Theory]
    [InlineData("fhir-pseudonymizer", null, null)]
    [InlineData(null, "fhir-pseudonymizer000000", null)]
    // derived keys are always 32 bytes, but can't be any stronger than their master key
    [InlineData("fhir-pseudonymizer", null, "project-a")]
    [InlineData(null, "fhir-pseudonymizer000000", "project-a")]
    public void CreateFromYamlConfigString_WithTooShortKeyFromAnonymizationConfig_ShouldThrow(
        string cryptoHashKey,
        string encryptKey,
        string keyDerivationContext
    )
    {
        var act = () =>
            AnonymizerConfigurationManager.CreateFromYamlConfigString(
                ConfigWithoutKeys,
                new AnonymizationConfig
                {
                    CryptoHashKey = cryptoHashKey,
                    EncryptKey = encryptKey,
                    KeyDerivationContext = keyDerivationContext,
                }
            );

        act.Should().Throw<AnonymizerConfigurationErrorsException>();
    }

    [Theory]
    // set in the YAML config
    [InlineData(LongEncryptKey, null)]
    // set via Anonymization__EncryptKey
    [InlineData(null, LongEncryptKey)]
    public void CreateFromYamlConfigString_WithStaticEncryptKeyLongerThan32Bytes_ShouldThrow(
        string yamlEncryptKey,
        string appSettingsEncryptKey
    )
    {
        var act = () =>
            AnonymizerConfigurationManager.CreateFromYamlConfigString(
                yamlEncryptKey is null
                    ? ConfigWithoutKeys
                    : ConfigWithKey("encryptKey", yamlEncryptKey),
                new AnonymizationConfig { EncryptKey = appSettingsEncryptKey }
            );

        act.Should().Throw<AnonymizerConfigurationErrorsException>();
    }

    [Theory]
    // set in the YAML config
    [InlineData(LongEncryptKey, null)]
    // set via Anonymization__EncryptKey
    [InlineData(null, LongEncryptKey)]
    public void CreateFromYamlConfigString_WithEncryptMasterKeyLongerThan32BytesAndKeyDerivationContext_ShouldNotThrow(
        string yamlEncryptKey,
        string appSettingsEncryptKey
    )
    {
        // only an encryptKey used as-is has to be exactly 32 bytes, a master key may be longer
        var act = () =>
            AnonymizerConfigurationManager.CreateFromYamlConfigString(
                yamlEncryptKey is null
                    ? ConfigWithoutKeys
                    : ConfigWithKey("encryptKey", yamlEncryptKey),
                new AnonymizationConfig
                {
                    EncryptKey = appSettingsEncryptKey,
                    KeyDerivationContext = "project-a",
                }
            );

        act.Should().NotThrow();
    }

    [Theory]
    [InlineData("cryptoHashKey", "a-shared-secret-key")]
    [InlineData("encryptKey", "fhir-pseudonymizer000000")]
    public void CreateFromYamlConfigString_WithTooShortKey_ShouldNotIncludeTheKeyInTheError(
        string keyName,
        string key
    )
    {
        var act = () =>
            AnonymizerConfigurationManager.CreateFromYamlConfigString(ConfigWithKey(keyName, key));

        act.Should()
            .Throw<AnonymizerConfigurationErrorsException>()
            .Which.Message.Should()
            .NotContain(key);
    }
}
