using System.Text;
using Confluent.Kafka;
using FhirPseudonymizer.Config;
using FhirPseudonymizer.Kafka;
using Hl7.Fhir.Model;
using Microsoft.Extensions.Logging;

namespace FhirPseudonymizer.Tests.Kafka;

public class KafkaProvenancePublisherTests
{
    private static KafkaProvenancePublisher CreatePublisher(
        IProducer<byte[], byte[]> producer,
        string provenanceTopic = "provenance-topic"
    )
    {
        return new KafkaProvenancePublisher(
            producer,
            new KafkaConfig { ProvenanceTopic = provenanceTopic },
            A.Fake<ILogger<KafkaProvenancePublisher>>()
        );
    }

    [Fact]
    public void Publish_WithPseudonymizedResource_ProducesProvenanceBundleToConfiguredTopic()
    {
        var producer = A.Fake<IProducer<byte[], byte[]>>();
        var publisher = CreatePublisher(producer);

        Message<byte[], byte[]> producedMessage = null;
        A.CallTo(() =>
                producer.Produce(
                    "provenance-topic",
                    A<Message<byte[], byte[]>>._,
                    A<Action<DeliveryReport<byte[], byte[]>>>._
                )
            )
            .Invokes(
                (
                    string _,
                    Message<byte[], byte[]> message,
                    Action<DeliveryReport<byte[], byte[]>> _
                ) => producedMessage = message
            );

        publisher.Publish(new Patient { Id = "456" }, new Patient { Id = "hashed-456" });

        producedMessage.Should().NotBeNull();
        Encoding.UTF8.GetString(producedMessage.Value).Should().Contain("\"Patient/hashed-456\"");
        Encoding.UTF8.GetString(producedMessage.Value).Should().Contain("\"Provenance\"");
    }

    [Fact]
    public void Publish_ForwardsGivenHeadersOntoTheProducedMessage()
    {
        var producer = A.Fake<IProducer<byte[], byte[]>>();
        var publisher = CreatePublisher(producer);

        var headers = new Headers { { "traceparent", "trace-123"u8.ToArray() } };

        Message<byte[], byte[]> producedMessage = null;
        A.CallTo(() =>
                producer.Produce(
                    A<string>._,
                    A<Message<byte[], byte[]>>._,
                    A<Action<DeliveryReport<byte[], byte[]>>>._
                )
            )
            .Invokes(
                (
                    string _,
                    Message<byte[], byte[]> message,
                    Action<DeliveryReport<byte[], byte[]>> _
                ) => producedMessage = message
            );

        publisher.Publish(new Patient { Id = "456" }, new Patient { Id = "hashed-456" }, headers);

        producedMessage.Headers.Should().BeSameAs(headers);
    }

    [Fact]
    public void Publish_UsesTheBundlesIdAsTheKafkaMessageKey()
    {
        var producer = A.Fake<IProducer<byte[], byte[]>>();
        var publisher = CreatePublisher(producer);

        var original = new Patient { Id = "456" };
        var pseudonymized = new Patient { Id = "hashed-456" };
        // the id is deterministic and doesn't depend on "recorded", so this independently computed
        // bundle's id matches whatever the publisher produces internally
        var expectedId = ProvenanceFactory
            .CreateBundle(original, pseudonymized, DateTimeOffset.UtcNow)
            .Id;

        Message<byte[], byte[]> producedMessage = null;
        A.CallTo(() =>
                producer.Produce(
                    A<string>._,
                    A<Message<byte[], byte[]>>._,
                    A<Action<DeliveryReport<byte[], byte[]>>>._
                )
            )
            .Invokes(
                (
                    string _,
                    Message<byte[], byte[]> message,
                    Action<DeliveryReport<byte[], byte[]>> _
                ) => producedMessage = message
            );

        publisher.Publish(original, pseudonymized);

        producedMessage.Key.Should().BeEquivalentTo(Encoding.UTF8.GetBytes(expectedId));
    }

    [Fact]
    public void Publish_WithResourceWithoutId_DoesNotProduceAnything()
    {
        var producer = A.Fake<IProducer<byte[], byte[]>>();
        var publisher = CreatePublisher(producer);

        publisher.Publish(null, new Patient());

        A.CallTo(() =>
                producer.Produce(
                    A<string>._,
                    A<Message<byte[], byte[]>>._,
                    A<Action<DeliveryReport<byte[], byte[]>>>._
                )
            )
            .MustNotHaveHappened();
    }

    [Fact]
    public void Publish_WhenProducerThrowsKafkaException_DoesNotThrow()
    {
        var producer = A.Fake<IProducer<byte[], byte[]>>();
        A.CallTo(() =>
                producer.Produce(
                    A<string>._,
                    A<Message<byte[], byte[]>>._,
                    A<Action<DeliveryReport<byte[], byte[]>>>._
                )
            )
            .Throws(new KafkaException(ErrorCode.Local_Transport));

        var publisher = CreatePublisher(producer);

        Action act = () => publisher.Publish(null, new Patient { Id = "123" });

        act.Should().NotThrow();
    }

    [Fact]
    public async Task PublishAsync_ReportsSuccessOnlyOnceTheBrokerAcknowledgedTheProvenance()
    {
        var producer = A.Fake<IProducer<byte[], byte[]>>();
        Action<DeliveryReport<byte[], byte[]>> deliveryHandler = null;
        A.CallTo(() =>
                producer.Produce(
                    "provenance-topic",
                    A<Message<byte[], byte[]>>._,
                    A<Action<DeliveryReport<byte[], byte[]>>>._
                )
            )
            .Invokes(
                (
                    string _,
                    Message<byte[], byte[]> _,
                    Action<DeliveryReport<byte[], byte[]>> handler
                ) => deliveryHandler = handler
            );
        var reported = new List<ProvenancePublishingException>();

        await CreatePublisher(producer)
            .PublishAsync(
                new Patient { Id = "456" },
                new Patient { Id = "hashed-456" },
                null,
                reported.Add,
                TestContext.Current.CancellationToken
            );

        reported.Should().BeEmpty();

        deliveryHandler(
            new DeliveryReport<byte[], byte[]> { Error = new Error(ErrorCode.NoError) }
        );

        reported.Should().ContainSingle().Which.Should().BeNull();
    }

    [Fact]
    public async Task PublishAsync_WhenTheBrokerRejectsTheProvenance_ReportsTheFailure()
    {
        var producer = A.Fake<IProducer<byte[], byte[]>>();
        A.CallTo(() =>
                producer.Produce(
                    A<string>._,
                    A<Message<byte[], byte[]>>._,
                    A<Action<DeliveryReport<byte[], byte[]>>>._
                )
            )
            .Invokes(
                (
                    string _,
                    Message<byte[], byte[]> _,
                    Action<DeliveryReport<byte[], byte[]>> handler
                ) =>
                    handler(
                        new DeliveryReport<byte[], byte[]>
                        {
                            Error = new Error(ErrorCode.TopicAuthorizationFailed),
                        }
                    )
            );
        var reported = new List<ProvenancePublishingException>();

        await CreatePublisher(producer)
            .PublishAsync(
                new Patient { Id = "456" },
                new Patient { Id = "hashed-456" },
                null,
                reported.Add,
                TestContext.Current.CancellationToken
            );

        reported
            .Should()
            .ContainSingle()
            .Which.InnerException.Should()
            .BeOfType<ProduceException<byte[], byte[]>>();
    }

    [Fact]
    public async Task PublishAsync_WhenProducingThrows_ReportsTheFailureInsteadOfThrowing()
    {
        var producer = A.Fake<IProducer<byte[], byte[]>>();
        A.CallTo(() =>
                producer.Produce(
                    A<string>._,
                    A<Message<byte[], byte[]>>._,
                    A<Action<DeliveryReport<byte[], byte[]>>>._
                )
            )
            .Throws(new KafkaException(ErrorCode.MsgSizeTooLarge));
        var reported = new List<ProvenancePublishingException>();

        await CreatePublisher(producer)
            .PublishAsync(
                new Patient { Id = "456" },
                new Patient { Id = "hashed-456" },
                null,
                reported.Add,
                TestContext.Current.CancellationToken
            );

        reported.Should().ContainSingle().Which.InnerException.Should().BeOfType<KafkaException>();
    }

    [Fact]
    public async Task PublishAsync_WhenTheProducerQueueIsFull_WaitsForRoomInsteadOfGivingUp()
    {
        var producer = A.Fake<IProducer<byte[], byte[]>>();
        A.CallTo(() =>
                producer.Produce(
                    A<string>._,
                    A<Message<byte[], byte[]>>._,
                    A<Action<DeliveryReport<byte[], byte[]>>>._
                )
            )
            .Throws(new KafkaException(ErrorCode.Local_QueueFull))
            .Once()
            .Then.Invokes(
                (
                    string _,
                    Message<byte[], byte[]> _,
                    Action<DeliveryReport<byte[], byte[]>> handler
                ) =>
                    handler(
                        new DeliveryReport<byte[], byte[]> { Error = new Error(ErrorCode.NoError) }
                    )
            );
        var reported = new List<ProvenancePublishingException>();

        await CreatePublisher(producer)
            .PublishAsync(
                new Patient { Id = "456" },
                new Patient { Id = "hashed-456" },
                null,
                reported.Add,
                TestContext.Current.CancellationToken
            );

        reported.Should().ContainSingle().Which.Should().BeNull();
        A.CallTo(() =>
                producer.Produce(
                    A<string>._,
                    A<Message<byte[], byte[]>>._,
                    A<Action<DeliveryReport<byte[], byte[]>>>._
                )
            )
            .MustHaveHappenedTwiceExactly();
    }

    [Fact]
    public async Task PublishAsync_WithNothingToDocument_ReportsSuccessRightAwayWithoutProducing()
    {
        var producer = A.Fake<IProducer<byte[], byte[]>>();
        var reported = new List<ProvenancePublishingException>();

        await CreatePublisher(producer)
            .PublishAsync(
                null,
                new Patient(),
                null,
                reported.Add,
                TestContext.Current.CancellationToken
            );

        reported.Should().ContainSingle().Which.Should().BeNull();
        A.CallTo(() =>
                producer.Produce(
                    A<string>._,
                    A<Message<byte[], byte[]>>._,
                    A<Action<DeliveryReport<byte[], byte[]>>>._
                )
            )
            .MustNotHaveHappened();
    }

    [Fact]
    public async Task PublishAsync_WithoutProvenanceConfigured_ReportsSuccessRightAway()
    {
        var reported = new List<ProvenancePublishingException>();

        await new NoopProvenancePublisher().PublishAsync(
            null,
            new Patient { Id = "hashed-456" },
            null,
            reported.Add,
            TestContext.Current.CancellationToken
        );

        reported.Should().ContainSingle().Which.Should().BeNull();
    }

    /// <summary>
    ///     The anonymizer mutates the resource it is handed in place and returns that same
    ///     instance, so the pre-image has to be snapshotted before anonymizing. This asserts the
    ///     snapshot really is detached, since a shallow hand-back would leave
    ///     entity[role=source] pointing at the pseudonymized resource.
    /// </summary>
    [Fact]
    public void CapturePreImage_ReturnsSnapshotUnaffectedByLaterInPlaceMutation()
    {
        var publisher = CreatePublisher(A.Fake<IProducer<byte[], byte[]>>());
        var resource = new Patient { Id = "original-id" };

        var preImage = publisher.CapturePreImage(resource);

        // stand in for what the anonymizer does to the caller's instance
        resource.Id = "pseudonymized-id";

        preImage.Should().NotBeSameAs(resource);
        preImage.Id.Should().Be("original-id");
    }

    [Fact]
    public void CapturePreImage_WithoutProvenanceConfigured_DoesNotPayForACopy()
    {
        new NoopProvenancePublisher()
            .CapturePreImage(new Patient { Id = "original-id" })
            .Should()
            .BeNull();
    }
}
