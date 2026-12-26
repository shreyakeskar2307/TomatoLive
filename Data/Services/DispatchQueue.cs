using System.Threading.Channels;

namespace TomatoLive.Services
{
    public class DispatchQueue
    {
        private readonly Channel<Guid> _channel =
            Channel.CreateUnbounded<Guid>();

        public ValueTask EnqueueAsync(Guid orderId)
        {
            return _channel.Writer.WriteAsync(orderId);
        }

        public IAsyncEnumerable<Guid> ReadAllAsync(
            CancellationToken cancellationToken)
        {
            return _channel.Reader.ReadAllAsync(cancellationToken);
        }
    }
}