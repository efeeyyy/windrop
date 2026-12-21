import XCTest
import Foundation
@testable import WinDropKit

/// DECISIONS 6: veri oturumunda boşta kalma. Süreler kısa tutulur; paylar yüklü CI makinesine göre geniştir.
final class IdleWatchTests: XCTestCase {
    /// Hiç ilerleme yoksa süre dolunca bir kez haber verilir.
    func testExpiresOnceWithoutActivity() {
        let watch = IdleWatch(timeout: 0.2)
        let fired = expectation(description: "süre doldu")
        fired.assertForOverFulfill = true
        let token = watch.arm { fired.fulfill() }
        wait(for: [fired], timeout: 10)
        XCTAssertTrue(watch.expired)
        token.cancel()
    }

    /// Yavaş gönderim: okuma (ACK) süreden uzun bekler ama yazmalar ilerler → bağlantı kesilmez; ilerleme durunca kesilir.
    func testActivityInOtherDirectionKeepsPendingReadAlive() {
        let watch = IdleWatch(timeout: 1.0)
        let fired = expectation(description: "ilerleme durunca süre doldu")
        let pendingRead = watch.arm { fired.fulfill() }
        for _ in 0..<25 {   // ≈2,5 sn: sürenin iki katından uzun
            Thread.sleep(forTimeInterval: 0.1)
            watch.touch()
        }
        XCTAssertFalse(watch.expired, "yazma ilerlerken bekleyen okuma zaman aşımına düşmemeli")
        wait(for: [fired], timeout: 10)
        XCTAssertTrue(watch.expired)
        pendingRead.cancel()
    }

    /// Biten işlemin zamanlayıcısı sonradan bağlantıyı kapatmaz.
    func testCancelledTokenNeverFires() {
        let watch = IdleWatch(timeout: 0.1)
        let fired = expectation(description: "çağrılmamalı")
        fired.isInverted = true
        watch.arm { fired.fulfill() }.cancel()
        wait(for: [fired], timeout: 0.5)
        XCTAssertFalse(watch.expired)
    }

    /// Uzun yerel işten (ör. özet hesaplama) sonra başlayan işlem tam süre alır; eski etkinlik onu hemen düşürmez.
    func testNewOperationGetsFullTimeoutAfterLocalPause() {
        let watch = IdleWatch(timeout: 1.0)
        watch.touch()
        Thread.sleep(forTimeInterval: 1.3)
        let fired = expectation(description: "hemen dolmamalı")
        fired.isInverted = true
        let token = watch.arm { fired.fulfill() }
        wait(for: [fired], timeout: 0.4)
        token.cancel()
        XCTAssertFalse(watch.expired)
    }
}
