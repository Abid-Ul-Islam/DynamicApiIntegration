using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Validation;
using DynamicApiIntegration.Testing;

namespace DynamicApiIntegration.Core.Tests.Validation;

public class IntegrationConfigurationValidatorTests
{
    private readonly IntegrationConfigurationValidator _validator = new();

    private static ApiEndpoint ValidEndpoint(string? tenant = null) => StoreContractTests.Endpoint("Stripe", tenant);

    private static ApiSubscription ValidSubscription(ApiEndpoint endpoint) => StoreContractTests.Subscription(endpoint, "CreatePayment");

    [Fact]
    public void Valid_configuration_passes()
    {
        var endpoint = ValidEndpoint();
        var auth = StoreContractTests.Auth(endpoint);
        auth.ExtraHeadersJson = """[{"Name":"X-Partner","Value":"{{TenantId}}","IsSecret":false,"Behavior":"Append"}]""";
        var subscription = ValidSubscription(endpoint);
        subscription.ExtraHeadersJson = """[{"name":"X-Region","value":"eu-west-1"}]""";
        subscription.RetryOnStatusCodes = "408, 429,500";
        subscription.SuccessStatusCodes = "200,404";
        var trigger = StoreContractTests.Trigger(subscription, "Order.Created", "Notify");
        trigger.ConditionExpressionJson = """{"path":"order.total","op":"gt","value":100}""";
        trigger.TokenMappingsJson = """{"OrderId":"order.id"}""";

        Assert.Empty(_validator.Validate(endpoint).Issues);
        Assert.Empty(_validator.Validate(auth, endpoint).Issues);
        Assert.Empty(_validator.Validate(subscription, endpoint).Issues);
        Assert.Empty(_validator.Validate(trigger, subscription).Issues);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Invalid_timeout_is_rejected_naming_the_field(int timeout)
    {
        var endpoint = ValidEndpoint();
        endpoint.DefaultTimeoutSeconds = timeout;

        var issue = Assert.Single(_validator.Validate(endpoint).Errors);
        Assert.Equal(nameof(ApiEndpoint.DefaultTimeoutSeconds), issue.Field);
    }

    [Theory]
    [InlineData("api.example.com/v1")]
    [InlineData("/relative")]
    [InlineData("ftp://files.example.com")]
    [InlineData("file:///etc/passwd")]
    [InlineData("")]
    public void Base_url_must_be_absolute_http_or_https(string baseUrl)
    {
        var endpoint = ValidEndpoint();
        endpoint.BaseUrl = baseUrl;

        Assert.Contains(_validator.Validate(endpoint).Errors, i => i.Field == nameof(ApiEndpoint.BaseUrl));
    }

    [Theory]
    [InlineData("https://user:password@api.example.com/v1", "user information")]
    [InlineData("https://api.example.com/v1#fragment", "fragment")]
    public void Base_url_must_not_contain_user_info_or_a_fragment(string baseUrl, string expected)
    {
        var endpoint = ValidEndpoint();
        endpoint.BaseUrl = baseUrl;

        var issue = Assert.Single(_validator.Validate(endpoint).Errors);
        Assert.Equal(nameof(ApiEndpoint.BaseUrl), issue.Field);
        Assert.Contains(expected, issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Malformed_extra_headers_json_identifies_subscription_and_field()
    {
        var endpoint = ValidEndpoint();
        var subscription = ValidSubscription(endpoint);
        subscription.ExtraHeadersJson = """[{"Name": "X-A" """;

        var issue = Assert.Single(_validator.Validate(subscription).Errors);
        Assert.Equal("Subscription 'CreatePayment'", issue.Target);
        Assert.Equal(nameof(ApiSubscription.ExtraHeadersJson), issue.Field);
    }

    [Fact]
    public void Bad_retry_status_code_list_names_the_invalid_entry()
    {
        var subscription = ValidSubscription(ValidEndpoint());
        subscription.RetryOnStatusCodes = "500,abc";

        var issue = Assert.Single(_validator.Validate(subscription).Errors);
        Assert.Equal(nameof(ApiSubscription.RetryOnStatusCodes), issue.Field);
        Assert.Contains("'abc'", issue.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("99")]
    [InlineData("600")]
    [InlineData("200,,201")]
    [InlineData("-1")]
    public void Out_of_range_or_empty_success_codes_are_rejected(string codes)
    {
        var subscription = ValidSubscription(ValidEndpoint());
        subscription.SuccessStatusCodes = codes;

        Assert.Contains(_validator.Validate(subscription).Errors, i => i.Field == nameof(ApiSubscription.SuccessStatusCodes));
    }

    [Fact]
    public void Negative_retry_values_are_rejected()
    {
        var subscription = ValidSubscription(ValidEndpoint());
        subscription.HttpMethod = HttpMethodType.Get;
        subscription.MaxRetryCount = -1;
        subscription.RetryDelayMilliseconds = -10;

        var fields = _validator.Validate(subscription).Errors.Select(i => i.Field).ToList();
        Assert.Contains(nameof(ApiSubscription.MaxRetryCount), fields);
        Assert.Contains(nameof(ApiSubscription.RetryDelayMilliseconds), fields);
    }

    [Theory]
    [InlineData("X-Bad\r\nInjected: yes", "ok")]
    [InlineData("X-Good", "value\r\nX-Injected: yes")]
    [InlineData("X-Good", "nul\0byte")]
    [InlineData("Bad Name", "ok")]
    public void Header_names_and_values_with_control_characters_are_rejected(string name, string value)
    {
        var subscription = ValidSubscription(ValidEndpoint());
        subscription.ExtraHeadersJson = System.Text.Json.JsonSerializer.Serialize(new[] { new HeaderEntry { Name = name, Value = value } });

        Assert.Contains(_validator.Validate(subscription).Errors, i => i.Field == nameof(ApiSubscription.ExtraHeadersJson));
    }

    [Theory]
    [InlineData(HttpMethodType.Get)]
    [InlineData(HttpMethodType.Delete)]
    public void Get_and_delete_with_payload_template_are_rejected(HttpMethodType method)
    {
        var subscription = ValidSubscription(ValidEndpoint());
        subscription.HttpMethod = method;
        subscription.PayloadTemplate = """{"id":"{{Id}}"}""";

        Assert.Contains(_validator.Validate(subscription).Errors, i => i.Field == nameof(ApiSubscription.PayloadTemplate));

        var lenient = new IntegrationConfigurationValidator(new ConfigurationValidationOptions { AllowBodyForGetAndDelete = true });
        Assert.True(lenient.Validate(subscription).IsValid);
    }

    [Fact]
    public void Post_retries_without_idempotency_key_is_a_warning_not_an_error()
    {
        var subscription = ValidSubscription(ValidEndpoint());
        subscription.HttpMethod = HttpMethodType.Post;
        subscription.MaxRetryCount = 3;

        var result = _validator.Validate(subscription);

        Assert.True(result.IsValid);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal(nameof(ApiSubscription.MaxRetryCount), warning.Field);
        Assert.Equal(0, subscription.GetEffectiveMaxRetryCount());

        subscription.EnableIdempotencyKey = true;
        Assert.Empty(_validator.Validate(subscription).Issues);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("[1,2]")]
    public void Malformed_condition_json_is_rejected(string json)
    {
        var subscription = ValidSubscription(ValidEndpoint());
        var trigger = StoreContractTests.Trigger(subscription, "Order.Created", "t");
        trigger.ConditionExpressionJson = json;

        Assert.Contains(_validator.Validate(trigger).Errors, i => i.Field == nameof(ApiTrigger.ConditionExpressionJson));
    }

    [Theory]
    [InlineData("{\"OrderId\":")]
    [InlineData("[\"order.id\"]")]
    [InlineData("{\"OrderId\": 5}")]
    [InlineData("{\"OrderId\": \"\"}")]
    public void Malformed_token_mappings_are_rejected(string json)
    {
        var subscription = ValidSubscription(ValidEndpoint());
        var trigger = StoreContractTests.Trigger(subscription, "Order.Created", "t");
        trigger.TokenMappingsJson = json;

        Assert.Contains(_validator.Validate(trigger).Errors, i => i.Field == nameof(ApiTrigger.TokenMappingsJson));
    }

    [Theory]
    [InlineData(AuthType.Bearer, nameof(EndpointAuth.BearerToken))]
    [InlineData(AuthType.Basic, nameof(EndpointAuth.Username))]
    [InlineData(AuthType.ApiKeyHeader, nameof(EndpointAuth.ApiKeyName))]
    [InlineData(AuthType.ApiKeyQuery, nameof(EndpointAuth.ApiKeyValue))]
    public void Auth_types_require_their_credential_fields(AuthType type, string field)
    {
        var auth = new EndpointAuth { EndpointId = Guid.NewGuid(), AuthType = type };

        Assert.Contains(_validator.Validate(auth).Errors, i => i.Field == field);
    }

    [Fact]
    public void Malformed_placeholders_in_templates_are_rejected()
    {
        var subscription = ValidSubscription(ValidEndpoint());
        subscription.RelativePath = "/orders/{{Order Id}}";
        subscription.QueryTemplate = "since={{Since";
        subscription.PayloadTemplate = """{"a":{{}}}""";
        subscription.ExtraHeadersJson = """[{"Name":"X-A","Value":"{{1x}}"}]""";

        var fields = _validator.Validate(subscription).Errors.Select(i => i.Field).ToList();
        Assert.Equal(
            [nameof(ApiSubscription.RelativePath), nameof(ApiSubscription.QueryTemplate), nameof(ApiSubscription.PayloadTemplate), nameof(ApiSubscription.ExtraHeadersJson)],
            fields);
    }

    [Fact]
    public void Throw_if_invalid_raises_configuration_exception_with_issues()
    {
        var endpoint = ValidEndpoint();
        endpoint.DefaultTimeoutSeconds = 0;

        var ex = Assert.Throws<EndpointConfigurationException>(() => _validator.Validate(endpoint).ThrowIfInvalid());
        Assert.Equal(ErrorCategory.Configuration, ex.Category);
        Assert.Single(ex.Issues);
    }

    // ----- Tenant rules ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("acme\n")]
    [InlineData("a\tb")]
    public void Invalid_tenant_id_on_configuration_is_rejected(string tenant)
    {
        Assert.Contains(_validator.Validate(ValidEndpoint(tenant)).Errors, i => i.Field == "TenantId");
    }

    [Fact]
    public void Tenant_id_longer_than_64_characters_is_rejected()
    {
        Assert.Contains(_validator.Validate(ValidEndpoint(new string('a', 65))).Errors, i => i.Field == "TenantId");
        Assert.True(_validator.Validate(ValidEndpoint(new string('a', 64))).IsValid);
    }

    [Fact]
    public void Subscription_in_a_different_tenant_than_its_endpoint_is_rejected()
    {
        var endpoint = ValidEndpoint("acme");
        var subscription = ValidSubscription(endpoint);
        subscription.TenantId = "globex";

        Assert.Contains(_validator.Validate(subscription, endpoint).Errors, i => i.Field == nameof(ApiSubscription.TenantId));
    }

    [Fact]
    public void Trigger_pointing_at_another_tenants_subscription_is_rejected()
    {
        var globexSubscription = ValidSubscription(ValidEndpoint("globex"));
        var acmeTrigger = StoreContractTests.Trigger(globexSubscription, "Order.Created", "steal", tenant: "acme");

        Assert.Contains(_validator.Validate(acmeTrigger, globexSubscription).Errors, i => i.Field == nameof(ApiTrigger.TenantId));

        var sharing = new IntegrationConfigurationValidator(new ConfigurationValidationOptions { EnableSharedConfiguration = true });
        Assert.Contains(sharing.Validate(acmeTrigger, globexSubscription).Errors, i => i.Field == nameof(ApiTrigger.TenantId));
    }

    [Fact]
    public void Tenant_trigger_may_target_a_shared_subscription_only_when_sharing_is_enabled()
    {
        var sharedSubscription = ValidSubscription(ValidEndpoint());
        var acmeTrigger = StoreContractTests.Trigger(sharedSubscription, "Order.Created", "t", tenant: "acme");

        Assert.False(_validator.Validate(acmeTrigger, sharedSubscription).IsValid);

        var sharing = new IntegrationConfigurationValidator(new ConfigurationValidationOptions { EnableSharedConfiguration = true });
        Assert.True(sharing.Validate(acmeTrigger, sharedSubscription).IsValid);
    }

    [Fact]
    public void Single_tenant_configuration_needs_no_tenant_setup()
    {
        var endpoint = ValidEndpoint();
        var subscription = ValidSubscription(endpoint);
        var trigger = StoreContractTests.Trigger(subscription, "Order.Created", "t");

        Assert.True(_validator.Validate(endpoint).IsValid);
        Assert.True(_validator.Validate(subscription, endpoint).IsValid);
        Assert.True(_validator.Validate(trigger, subscription).IsValid);
    }

    [Fact]
    public void Basic_user_name_with_a_colon_is_rejected()
    {
        var auth = new EndpointAuth { EndpointId = Guid.NewGuid(), AuthType = AuthType.Basic, Username = "a:b", Password = "pw" };
        var reference = new EndpointAuth { EndpointId = auth.EndpointId, AuthType = AuthType.Basic, Username = "env:USER", Password = "env:PW", ResolveSecretsViaResolver = true };

        // A literal is checked here; a secret reference is checked once resolved, at execution time.
        Assert.Contains(_validator.Validate(auth).Errors, i => i.Field == nameof(EndpointAuth.Username));
        Assert.DoesNotContain(_validator.Validate(reference).Errors, i => i.Field == nameof(EndpointAuth.Username));
    }
}
