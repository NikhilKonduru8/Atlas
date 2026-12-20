import Foundation

/// A "friend build" is a copy of Atlas with an Anthropic API key built in and the model locked,
/// to give to someone without handing them the key.
///
/// As committed, this file makes an ordinary build. The friend build on GitHub Actions
/// (`macos-app.yml`, input `friend_build`) rewrites the three values below before compiling: the
/// key comes from a repository secret and is never committed. The key is stored XOR-ed with a
/// random pad, so it doesn't appear as plain text in the app's binary.
enum FriendBuild {
    static let lockedModel: String? = nil
    private static let pad: [UInt8] = []
    private static let data: [UInt8] = []

    static var isLocked: Bool { lockedModel != nil }

    /// The built-in key, or nil in an ordinary build.
    static var embeddedKey: String? {
        guard !data.isEmpty, data.count == pad.count else { return nil }
        return String(bytes: zip(data, pad).map { $0 ^ $1 }, encoding: .utf8)
    }
}
