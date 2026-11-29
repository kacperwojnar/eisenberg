# RabbitMQ with the delayed-message exchange plugin. MassTransit's message scheduler uses it for the
# sign-in deadline, the reinterpretation timeouts, the one-hour read retry and delayed redelivery.
# Keep the plugin's major.minor in step with the broker's.
ARG RABBITMQ_IMAGE=rabbitmq:4.2-management
FROM ${RABBITMQ_IMAGE}
ARG DELAYED_VERSION=4.2.0
ADD https://github.com/rabbitmq/rabbitmq-delayed-message-exchange/releases/download/v${DELAYED_VERSION}/rabbitmq_delayed_message_exchange-${DELAYED_VERSION}.ez /opt/rabbitmq/plugins/
RUN chmod 644 /opt/rabbitmq/plugins/*.ez \
 && rabbitmq-plugins enable --offline rabbitmq_delayed_message_exchange
