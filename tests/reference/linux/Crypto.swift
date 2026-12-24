import Foundation

// Stand-in for CryptoKit so the exporter also builds on Linux without a package
// download. FIPS 180-4 SHA-256; macOS verification uses the system CryptoKit.
public struct SHA256 {
    private var pending = Data()
    public init() {}
    public mutating func update(data: Data) { pending.append(data) }
    public func finalize() -> [UInt8] { Self.hash(data: pending) }
    private static let k: [UInt32] = {
        var primes: [Int] = [], n = 2
        while primes.count < 64 { if !primes.contains(where: { n % $0 == 0 }) { primes.append(n) }; n += 1 }
        return primes.map { root($0, cube: true) }
    }()
    private static let initial: [UInt32] = [2, 3, 5, 7, 11, 13, 17, 19].map { root($0, cube: false) }

    /// First 32 fractional bits of a square or cube root, by integer search.
    private static func root(_ n: Int, cube: Bool) -> UInt32 {
        var low: UInt64 = 0, high: UInt64 = 1 << 36
        while high - low > 1 {
            let middle = (low + high) / 2
            let square = middle.multipliedFullWidth(by: middle)
            let above: Bool
            if cube {
                // middle^3 > n * 2^96, compared with the top 64 bits of the square kept exact.
                let lowPart = square.low.multipliedFullWidth(by: middle)
                let highPart = square.high &* middle &+ lowPart.high
                above = highPart >= UInt64(n) << 32
            } else { above = square.high >= UInt64(n) }
            if above { high = middle } else { low = middle }
        }
        return UInt32(truncatingIfNeeded: low)
    }

    public static func hash(data: Data) -> [UInt8] {
        var message = [UInt8](data)
        let bits = UInt64(message.count) * 8
        message.append(0x80)
        while message.count % 64 != 56 { message.append(0) }
        message += (0..<8).map { UInt8(truncatingIfNeeded: bits >> (56 - 8 * UInt64($0))) }
        func rotate(_ x: UInt32, _ n: UInt32) -> UInt32 { x >> n | x << (32 - n) }
        var h = initial
        var w = [UInt32](repeating: 0, count: 64)
        for block in stride(from: 0, to: message.count, by: 64) {
            for i in 0..<16 { w[i] = (0..<4).reduce(0) { $0 << 8 | UInt32(message[block + i * 4 + $1]) } }
            for i in 16..<64 {
                let a = w[i - 15], b = w[i - 2]
                w[i] = w[i - 16] &+ (rotate(a, 7) ^ rotate(a, 18) ^ a >> 3) &+ w[i - 7] &+ (rotate(b, 17) ^ rotate(b, 19) ^ b >> 10)
            }
            var v = h
            for i in 0..<64 {
                let s1 = rotate(v[4], 6) ^ rotate(v[4], 11) ^ rotate(v[4], 25)
                let t1 = v[7] &+ s1 &+ (v[4] & v[5] ^ ~v[4] & v[6]) &+ k[i] &+ w[i]
                let s0 = rotate(v[0], 2) ^ rotate(v[0], 13) ^ rotate(v[0], 22)
                let t2 = s0 &+ (v[0] & v[1] ^ v[0] & v[2] ^ v[1] & v[2])
                v = [t1 &+ t2, v[0], v[1], v[2], v[3] &+ t1, v[4], v[5], v[6]]
            }
            for i in 0..<8 { h[i] = h[i] &+ v[i] }
        }
        return h.flatMap { word in (0..<4).map { UInt8(truncatingIfNeeded: word >> (24 - 8 * UInt32($0))) } }
    }
}
