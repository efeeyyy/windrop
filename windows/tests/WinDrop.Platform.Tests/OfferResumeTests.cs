using System.Net.Sockets;
using WinDrop.Core.Noise;
using WinDrop.Core.Protocol;
using WinDrop.Core.Session;
using WinDrop.Core.Transfer;
using Xunit;

namespace WinDrop.Platform.Tests;

/// <summary>Onay beklerken BLE oturumu yenilenen gelen teklif ve çerçeve ortasında kapanan TCP'den devam.</summary>
public class OfferResumeTests
{
    private static readonly TimeSpan Resume = TimeSpan.FromSeconds(20);

    private sealed class Offers
    {
        public readonly List<OfferRequest> Shown = [];
        private readonly TaskCompletionSource<OfferRequest> _first = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Offers(Harness h) => h.Coord.OfferReceived += o =>
        {
            lock (Shown) Shown.Add(o);
            _first.TrySetResult(o);
        };

        public Task<OfferRequest> FirstAsync() => _first.Task.WaitAsync(T.Wait);
        public int Count { get { lock (Shown) return Shown.Count; } }
    }

    private static Harness Create(ManualTimeProvider clock, bool trustPhone = true) =>
        new(autoAccept: false, trustPhone: trustPhone, time: clock, timeouts: new TransferTimeouts { Poll = TimeSpan.FromMilliseconds(20) });

    private static TransferPhase PhaseOf(Harness h, TransferId id) => h.Coord.Transfers.Single(t => t.Id.Equals(id)).Phase;

    /// <summary>iPhone'un oturumu kapanır; PC kopukluğu işleyip yeni oturum beklemeye geçene kadar beklenir.</summary>
    private static async Task DropAsync(Harness h, Phone phone, ManualTimeProvider clock)
    {
        phone.Link.Close();
        await h.LinkTasks[^1].WaitAsync(T.Wait);
        await Poll.UntilAsync(() => clock.HasTimerDue(Resume), "yeni oturum beklemesi kurulmadı");
    }

    private static async Task SendAndCompleteAsync(Harness h, Phone phone, TransferId id, byte[] data)
    {
        var addr = Assert.IsType<AddrMessage>(await phone.ReceiveAsync());
        var (channel, client) = await T.ConnectDataAsync(addr.Candidates[0].Port, id, h.PhoneKey, h.PcPublicKey,
            xx: phone.Channel.Kind == HandshakeKind.XX);
        using (client)
        using (channel)
        {
            var sent = await new FileSender(channel, [new MemoryFileSource("x.bin", data)]).RunAsync().WaitAsync(T.Wait);
            Assert.Equal(TransferOutcome.Completed, sent.Outcome);
        }
        var final = await h.Coord.WaitAsync(id).WaitAsync(T.Wait);
        Assert.Equal(TransferPhase.Completed, final.Phase);
        Assert.Equal(T.Sha(data), T.Sha(await File.ReadAllBytesAsync(final.SavedPath!)));
    }

    [Fact]
    public async Task SessionRenewedAfter20s_SameOffer_ThenAccept_Completes_SingleWindow()
    {
        var clock = new ManualTimeProvider();
        await using var h = Create(clock);
        var offers = new Offers(h);
        var data = T.Random(50_000, 21);
        var id = TransferId.Create();
        var offer = new OfferMessage(id, 1, data.Length, ["x.bin"]);

        using var first = await h.ConnectPhoneAsync(WifiState.Connected);
        await first.SendAsync(offer);
        await offers.FirstAsync();
        clock.Advance(TimeSpan.FromSeconds(20));
        await DropAsync(h, first, clock);

        using var second = await h.ConnectPhoneAsync(WifiState.Connected);
        await second.SendAsync(offer);
        await second.SendAsync(new OfferMessage(id, 1, data.Length, ["x.bin"]));   // aynı oturumda yineleme: etkisiz
        clock.Advance(TimeSpan.FromSeconds(30));   // yeniden bağlandı: kopukluk süresi artık işlemez
        Assert.Equal(TransferPhase.AwaitingApproval, PhaseOf(h, id));

        h.Coord.RespondToOffer(id, true);
        Assert.Equal(id, Assert.IsType<AcceptMessage>(await second.ReceiveAsync()).TransferId);
        await SendAndCompleteAsync(h, second, id, data);
        Assert.Equal(1, offers.Count);
        Assert.Single(h.Coord.Transfers);
    }

    [Fact]
    public async Task RenewedOffer_DoesNotRestartApprovalTimeout()
    {
        var clock = new ManualTimeProvider();
        await using var h = Create(clock);
        var offers = new Offers(h);
        var offer = new OfferMessage(TransferId.Create(), 1, 10, ["x"]);

        using var first = await h.ConnectPhoneAsync(WifiState.Connected);
        await first.SendAsync(offer);
        await offers.FirstAsync();
        clock.Advance(TimeSpan.FromSeconds(30));
        await DropAsync(h, first, clock);
        using var second = await h.ConnectPhoneAsync(WifiState.Connected);
        await second.SendAsync(offer);
        await second.SendAsync(new HelloMessage(1, "Test iPhone", ["tcp"], WifiState.Connected, false));
        await Task.Delay(100);

        clock.Advance(TimeSpan.FromSeconds(31));   // ilk tekliften 61 sn sonra
        Assert.Equal("declined", Assert.IsType<RejectMessage>(await second.ReceiveAsync()).Reason);
        Assert.Equal(TransferPhase.Rejected, (await h.Coord.WaitAsync(offer.TransferId).WaitAsync(T.Wait)).Phase);
    }

    [Fact]
    public async Task AcceptWhileDisconnected_IsDeliveredOnNewSession()
    {
        var clock = new ManualTimeProvider();
        await using var h = Create(clock);
        var offers = new Offers(h);
        var data = T.Random(30_000, 22);
        var id = TransferId.Create();
        var offer = new OfferMessage(id, 1, data.Length, ["x.bin"]);

        using var first = await h.ConnectPhoneAsync(WifiState.Connected);
        await first.SendAsync(offer);
        await offers.FirstAsync();
        await DropAsync(h, first, clock);
        h.Coord.RespondToOffer(id, true);

        using var second = await h.ConnectPhoneAsync(WifiState.Connected);
        await second.SendAsync(offer);
        Assert.Equal(id, Assert.IsType<AcceptMessage>(await second.ReceiveAsync()).TransferId);
        await SendAndCompleteAsync(h, second, id, data);
        Assert.Equal(1, offers.Count);
    }

    [Fact]
    public async Task PeerReturnsWithoutRepeatingOffer_AcceptGoesToItsSessionAfterWait()
    {
        var clock = new ManualTimeProvider();
        await using var h = Create(clock);
        var offers = new Offers(h);
        var data = T.Random(10_000, 27);
        var id = TransferId.Create();

        using var first = await h.ConnectPhoneAsync(WifiState.Connected);
        await first.SendAsync(new OfferMessage(id, 1, data.Length, ["x.bin"]));
        await offers.FirstAsync();
        await DropAsync(h, first, clock);
        h.Coord.RespondToOffer(id, true);
        using var second = await h.ConnectPhoneAsync(WifiState.Connected);   // iPhone teklifi bir kez yineledi, bir daha yollamaz

        clock.Advance(TimeSpan.FromSeconds(21));
        Assert.Equal(id, Assert.IsType<AcceptMessage>(await second.ReceiveAsync()).TransferId);
        await SendAndCompleteAsync(h, second, id, data);
    }

    [Fact]
    public async Task AcceptWrittenToDeadSession_IsRepeatedOnNewSession()
    {
        var clock = new ManualTimeProvider();
        await using var h = Create(clock);
        var offers = new Offers(h);
        var data = T.Random(30_000, 23);
        var id = TransferId.Create();
        var offer = new OfferMessage(id, 1, data.Length, ["x.bin"]);

        using var first = await h.ConnectPhoneAsync(WifiState.Connected);
        await first.SendAsync(offer);
        await offers.FirstAsync();
        h.Coord.RespondToOffer(id, true);   // PC oturumun öldüğünü henüz bilmiyor; iPhone bunu hiç okumaz
        await Poll.UntilAsync(() => PhaseOf(h, id) == TransferPhase.Connecting, "kabul işlenmedi");

        using var second = await h.ConnectPhoneAsync(WifiState.Connected);
        await second.SendAsync(offer);
        Assert.Equal(id, Assert.IsType<AcceptMessage>(await second.ReceiveAsync()).TransferId);
        await SendAndCompleteAsync(h, second, id, data);
    }

    [Fact]
    public async Task RejectWhileDisconnected_IsDeliveredOnNewSession()
    {
        var clock = new ManualTimeProvider();
        await using var h = Create(clock);
        var offers = new Offers(h);
        var offer = new OfferMessage(TransferId.Create(), 1, 10, ["x"]);

        using var first = await h.ConnectPhoneAsync(WifiState.Connected);
        await first.SendAsync(offer);
        await offers.FirstAsync();
        await DropAsync(h, first, clock);
        h.Coord.RespondToOffer(offer.TransferId, false);
        Assert.Equal(TransferPhase.Rejected, (await h.Coord.WaitAsync(offer.TransferId).WaitAsync(T.Wait)).Phase);

        using var second = await h.ConnectPhoneAsync(WifiState.Connected);
        await second.SendAsync(offer);
        Assert.Equal("declined", Assert.IsType<RejectMessage>(await second.ReceiveAsync()).Reason);
        Assert.Equal(1, offers.Count);
    }

    [Fact]
    public async Task CancelFromNewSession_IsProcessed()
    {
        var clock = new ManualTimeProvider();
        await using var h = Create(clock);
        var offers = new Offers(h);
        var offer = new OfferMessage(TransferId.Create(), 1, 10, ["x"]);

        using var first = await h.ConnectPhoneAsync(WifiState.Connected);
        await first.SendAsync(offer);
        await offers.FirstAsync();
        await DropAsync(h, first, clock);
        using var second = await h.ConnectPhoneAsync(WifiState.Connected);
        await second.SendAsync(new CancelSignalMessage(offer.TransferId));
        var final = await h.Coord.WaitAsync(offer.TransferId).WaitAsync(T.Wait);
        Assert.Equal(TransferPhase.Canceled, final.Phase);
        Assert.Equal(UserErrorCode.RemoteCanceled, final.ErrorInfo!.Parts[0].Code);
    }

    [Fact]
    public async Task PeerDoesNotReturnInTime_FailsBleDisconnected()
    {
        var clock = new ManualTimeProvider();
        await using var h = Create(clock);
        var offers = new Offers(h);
        var offer = new OfferMessage(TransferId.Create(), 1, 10, ["x"]);

        using var first = await h.ConnectPhoneAsync(WifiState.Connected);
        await first.SendAsync(offer);
        await offers.FirstAsync();
        await DropAsync(h, first, clock);
        clock.Advance(TimeSpan.FromSeconds(19));
        await Task.Delay(100);
        Assert.Equal(TransferPhase.AwaitingApproval, PhaseOf(h, offer.TransferId));

        clock.Advance(TimeSpan.FromSeconds(2));
        var final = await h.Coord.WaitAsync(offer.TransferId).WaitAsync(T.Wait);
        Assert.Equal(TransferPhase.Failed, final.Phase);
        Assert.Equal(UserErrorCode.BleDisconnected, final.ErrorInfo!.Parts[0].Code);
    }

    [Theory]
    [InlineData(2, 10, "x")]    // dosya sayısı
    [InlineData(1, 11, "x")]    // toplam boyut
    [InlineData(1, 10, "y")]    // dosya adı
    public async Task SameIdDifferentContent_IsNotRebound(int count, long total, string name)
    {
        var clock = new ManualTimeProvider();
        await using var h = Create(clock);
        var offers = new Offers(h);
        var id = TransferId.Create();

        using var first = await h.ConnectPhoneAsync(WifiState.Connected);
        await first.SendAsync(new OfferMessage(id, 1, 10, ["x"]));
        await offers.FirstAsync();
        await DropAsync(h, first, clock);

        using var second = await h.ConnectPhoneAsync(WifiState.Connected);
        await second.SendAsync(new OfferMessage(id, count, total, [name]));
        await second.SendAsync(new HelloMessage(1, "Test iPhone", ["tcp"], WifiState.Connected, false));
        await Task.Delay(100);
        h.Coord.RespondToOffer(id, true);
        clock.Advance(TimeSpan.FromSeconds(21));

        var final = await h.Coord.WaitAsync(id).WaitAsync(T.Wait);
        Assert.Equal(TransferPhase.Failed, final.Phase);
        Assert.Equal(UserErrorCode.BleDisconnected, final.ErrorInfo!.Parts[0].Code);
        Assert.Equal(1, offers.Count);
    }

    [Fact]
    public async Task SameIdDifferentKey_IsNotRebound()
    {
        var clock = new ManualTimeProvider();
        await using var h = Create(clock);
        var offers = new Offers(h);
        var offer = new OfferMessage(TransferId.Create(), 1, 10, ["x"]);
        using var other = NoiseKeyPair.Generate();
        h.Trusted.Add(other.PublicKey, "Other iPhone");

        using var first = await h.ConnectPhoneAsync(WifiState.Connected);
        await first.SendAsync(offer);
        await offers.FirstAsync();
        await DropAsync(h, first, clock);

        using var stranger = await h.ConnectPhoneAsync(WifiState.Connected, key: other);
        await stranger.SendAsync(offer);
        await stranger.SendAsync(new HelloMessage(1, "Other iPhone", ["tcp"], WifiState.Connected, false));
        await Task.Delay(100);
        h.Coord.RespondToOffer(offer.TransferId, true);
        clock.Advance(TimeSpan.FromSeconds(21));

        var final = await h.Coord.WaitAsync(offer.TransferId).WaitAsync(T.Wait);
        Assert.Equal(TransferPhase.Failed, final.Phase);
        Assert.Equal(UserErrorCode.BleDisconnected, final.ErrorInfo!.Parts[0].Code);
        Assert.Equal(1, offers.Count);
    }

    [Fact]
    public async Task OldSessionClosingLate_DoesNotDropReboundTransfer()
    {
        var clock = new ManualTimeProvider();
        await using var h = Create(clock);
        var offers = new Offers(h);
        var data = T.Random(20_000, 24);
        var id = TransferId.Create();
        var offer = new OfferMessage(id, 1, data.Length, ["x.bin"]);

        // Eski oturumun kapanışı yeni oturum teklifi bağladıktan SONRA işlenir: eski bağlantının okuması elle geciktirilir.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var first = await h.ConnectPhoneAsync(WifiState.Connected, wrapPc: link => new HeldCloseLink(link, release.Task));
        await first.SendAsync(offer);
        await offers.FirstAsync();
        using var second = await h.ConnectPhoneAsync(WifiState.Connected);
        await second.SendAsync(offer);
        release.SetResult();
        await h.LinkTasks[0].WaitAsync(T.Wait);
        clock.Advance(TimeSpan.FromSeconds(25));
        await Task.Delay(100);
        Assert.Equal(TransferPhase.AwaitingApproval, PhaseOf(h, id));

        h.Coord.RespondToOffer(id, true);
        Assert.IsType<AcceptMessage>(await second.ReceiveAsync());
        await SendAndCompleteAsync(h, second, id, data);
        Assert.Equal(1, offers.Count);
    }

    [Fact]
    public async Task UnknownPeer_NewSession_UpdatesVerificationCode_WithoutSecondOffer()
    {
        var clock = new ManualTimeProvider();
        await using var h = Create(clock, trustPhone: false);
        var offers = new Offers(h);
        var updated = new TaskCompletionSource<OfferRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Coord.OfferUpdated += o => updated.TrySetResult(o);
        var data = T.Random(20_000, 25);
        var id = TransferId.Create();
        var offer = new OfferMessage(id, 1, data.Length, ["x.bin"]);

        using var first = await h.ConnectPhoneAsync(WifiState.Connected, xx: true);
        await first.SendAsync(offer);
        Assert.Equal(first.Sas, (await offers.FirstAsync()).VerificationCode);
        await DropAsync(h, first, clock);

        using var second = await h.ConnectPhoneAsync(WifiState.Connected, xx: true);
        await second.SendAsync(offer);
        var update = await updated.Task.WaitAsync(T.Wait);
        Assert.Equal(id, update.Id);
        Assert.Equal(second.Sas, update.VerificationCode);

        h.Coord.RespondToOffer(id, true);
        Assert.IsType<AcceptMessage>(await second.ReceiveAsync());
        await SendAndCompleteAsync(h, second, id, data);
        Assert.Equal(1, offers.Count);
        Assert.NotNull(h.Trusted.FindByPublicKey(h.PhoneKey.PublicKey));
    }

    /// <summary>Oturum kapatıldığında okuma, <c>release</c> tamamlanana kadar dönmez (kapanış geç işlenir).</summary>
    private sealed class HeldCloseLink(IBleLink inner, Task release) : IBleLink
    {
        public int Mtu => inner.Mtu;
        public ValueTask SendAsync(ReadOnlyMemory<byte> gattPayload, CancellationToken ct) => inner.SendAsync(gattPayload, ct);

        public async ValueTask<byte[]?> ReceiveAsync(CancellationToken ct)
        {
            try { return await inner.ReceiveAsync(ct); }
            catch (OperationCanceledException)
            {
                await release;
                throw;
            }
        }
    }

    // ---------------------------------------------------------------- çerçeve ortasında kapanan TCP

    /// <summary>Yazılanı sayan akış; kurulunca bir sonraki çerçeveden yalnız ilk <c>keep</c> bayt gider ve gönderim yönü kapanır (FIN).</summary>
    private sealed class CuttingStream(NetworkStream inner, Socket socket) : Stream
    {
        public int CutAfterFrames = -1;
        public int Keep;

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => inner.ReadAsync(buffer, ct);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            if (CutAfterFrames < 0 || CutAfterFrames-- > 0)
            {
                await inner.WriteAsync(buffer, ct);
                return;
            }
            await inner.WriteAsync(buffer[..Keep], ct);
            socket.Shutdown(SocketShutdown.Send);
            throw new IOException("kesildi");
        }
    }

    [Theory]
    [InlineData(1)]      // uzunluk önekinin ortası
    [InlineData(1000)]   // gövdenin ortası
    public async Task TcpCutInsideFrame_KeepsPartialFile_AndResumes(int keep)
    {
        await using var h = new Harness();
        using var phone = await h.ConnectPhoneAsync(WifiState.Connected);
        var data = T.Random(6_000_000, 26);
        var id = TransferId.Create();
        await phone.SendAsync(new OfferMessage(id, 1, data.Length, ["x.bin"]));
        Assert.IsType<AcceptMessage>(await phone.ReceiveAsync());
        var addr = Assert.IsType<AddrMessage>(await phone.ReceiveAsync());

        using (var client = new TcpClient(AddressFamily.InterNetwork))
        {
            await client.ConnectAsync("127.0.0.1", addr.Candidates[0].Port).WaitAsync(T.Wait);
            var stream = new CuttingStream(client.GetStream(), client.Client);
            using var channel = await SecureChannel.ConnectIkAsync(new TcpMessageTransport(stream),
                Prefix.Create(TransportKind.Tcp, id), h.PhoneKey, h.PcPublicKey).WaitAsync(T.Wait);
            stream.Keep = keep;
            stream.CutAfterFrames = 80;  // ~5 MB tam gider (ilk ACK 4 MiB'te): devam ofseti oluşur
            await Assert.ThrowsAnyAsync<IOException>(() =>
                new FileSender(channel, [new MemoryFileSource("x.bin", data)]).RunAsync().WaitAsync(T.Wait));

            // PC kesilmeyi bağlantı kopması sayar: aktarım düşmez, yeniden bağlanma bekler.
            await Poll.UntilAsync(() => PhaseOf(h, id) != TransferPhase.Active, "PC kopmayı işlemedi");
            Assert.Equal(TransferPhase.Connecting, PhaseOf(h, id));
        }
        var partial = Directory.GetFiles(Path.Combine(h.Dir.Path, "pc", "partial"), "*.part", SearchOption.AllDirectories);
        Assert.True(new FileInfo(Assert.Single(partial)).Length > 0);

        var (second, secondClient) = await T.ConnectDataAsync(addr.Candidates[0].Port, id, h.PhoneKey, h.PcPublicKey);
        using (secondClient)
        using (second)
        {
            var sent = await new FileSender(second, [new MemoryFileSource("x.bin", data)]).RunAsync().WaitAsync(T.Wait);
            Assert.Equal(TransferOutcome.Completed, sent.Outcome);
            Assert.True(sent.ResumeOffsets.Values.Sum() > 0);
        }
        var final = await h.Coord.WaitAsync(id).WaitAsync(T.Wait);
        Assert.Equal(TransferPhase.Completed, final.Phase);
        Assert.Equal(T.Sha(data), T.Sha(await File.ReadAllBytesAsync(final.SavedPath!)));
    }
}
