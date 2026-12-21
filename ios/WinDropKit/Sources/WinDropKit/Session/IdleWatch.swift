import Foundation
import Dispatch

/// Veri oturumunun boşta kalma bekçisi (DECISIONS 6: 30 sn). Süre, bekleyen işlemin başlangıcından ya da oturumdaki SON
/// ilerlemeden (okuma veya yazma, hangi yönde olursa olsun) sayılır.
///
/// Gönderirken okuma tarafı yalnız ACK bekler ve alıcı ACK'i 4 MiB'da bir yollar: süre yalnız okumaya bağlı olsaydı yavaş
/// ama sağlam bir bağlantı (≈140 KB/s altı) kesilirdi.
public final class IdleWatch: @unchecked Sendable {
    /// Bekleyen tek işlemin kaydı; işlem bitince `cancel()` çağrılır.
    public final class Token: @unchecked Sendable {
        private let lock = NSLock()
        private var active = true
        fileprivate let startedAt: UInt64

        fileprivate init(startedAt: UInt64) { self.startedAt = startedAt }

        public func cancel() { lock.lock(); active = false; lock.unlock() }
        fileprivate var isActive: Bool { lock.lock(); defer { lock.unlock() }; return active }
    }

    private let timeoutNanos: UInt64
    private let queue: DispatchQueue
    private let lock = NSLock()
    private var lastActivity: UInt64 = 0
    private var hasExpired = false

    public init(timeout: TimeInterval, queue: DispatchQueue = .global()) {
        self.timeoutNanos = UInt64(max(0, timeout) * 1_000_000_000)
        self.queue = queue
    }

    /// Süre doldu mu (bekleyen işlemin hatası "zaman aşımı" olarak gösterilsin diye).
    public var expired: Bool { lock.lock(); defer { lock.unlock() }; return hasExpired }

    /// Oturumda veri ilerledi (okuma ya da yazma tamamlandı).
    public func touch() {
        let now = DispatchTime.now().uptimeNanoseconds
        lock.lock(); lastActivity = max(lastActivity, now); lock.unlock()
    }

    /// Bekleyen bir işlemi izler. Süre dolarsa `onExpire` bir kez çağrılır (bağlantıyı kapatmalı).
    public func arm(onExpire: @escaping @Sendable () -> Void) -> Token {
        let token = Token(startedAt: DispatchTime.now().uptimeNanoseconds)
        schedule(token, at: token.startedAt + timeoutNanos, onExpire)
        return token
    }

    private func schedule(_ token: Token, at deadline: UInt64, _ onExpire: @escaping @Sendable () -> Void) {
        queue.asyncAfter(deadline: DispatchTime(uptimeNanoseconds: deadline)) { [weak self] in
            guard let self, token.isActive else { return }
            self.lock.lock()
            let due = max(token.startedAt, self.lastActivity) + self.timeoutNanos
            let isDue = DispatchTime.now().uptimeNanoseconds >= due
            if isDue { self.hasExpired = true }
            self.lock.unlock()
            if isDue { onExpire() } else { self.schedule(token, at: due, onExpire) }
        }
    }
}
