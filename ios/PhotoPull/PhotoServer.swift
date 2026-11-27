import Foundation
import Photos
import Darwin
import UniformTypeIdentifiers

/// Serves the photo library to the PC over the USB cable.
///
/// The PC asks Apple's usbmux service (installed with iTunes / Apple Devices) to open a TCP tunnel to
/// port 47830 on the phone, so we only listen on the loopback interface: nothing is reachable over Wi-Fi.
///
/// Protocol, one request per line, many requests per connection:
///   "LIST\n"            -> [u32 BE length][JSON array of {id, r, name, date, size}]
///   "GET\t<id>\t<r>\n"   -> chunks of [u32 BE length][bytes], ended by a 0 length chunk;
///                          or 0xFFFFFFFF then [u32 BE length][UTF-8 error message].
final class PhotoServer: ObservableObject {
    static let port: UInt16 = 47830

    @Published var status = "Tap Start to share your library with your PC."
    @Published var running = false
    @Published var libraryCount = -1
    @Published var sentFiles = 0
    @Published var sentBytes: Int64 = 0
    @Published var connections = 0
    @Published var currentFile = ""

    private var started = false
    private var listenFD: Int32 = -1
    private var generation = 0
    private var assets: [String: PHAsset] = [:]
    private let lock = NSLock()

    /// Original files only, plus the edited version when a photo or video was edited.
    private static let wanted: [PHAssetResourceType] = [
        .photo, .video, .pairedVideo, .alternatePhoto, .fullSizePhoto, .fullSizeVideo, .fullSizePairedVideo,
    ]
    private static let edited: [PHAssetResourceType] = [.fullSizePhoto, .fullSizeVideo, .fullSizePairedVideo]

    // MARK: - Start / stop

    func start() {
        PHPhotoLibrary.requestAuthorization(for: .readWrite) { auth in
            DispatchQueue.main.async {
                switch auth {
                case .authorized:
                    self.started = true
                    self.startListening()
                case .limited:
                    self.started = true
                    self.startListening()
                    self.status = "Only the photos you picked can be sent. For all of them: Settings → Privacy & Security → Photos → PhotoPull → Full Access."
                default:
                    self.status = "Photos access is off. Turn it on in Settings → Privacy & Security → Photos → PhotoPull → Full Access."
                }
            }
        }
    }

    /// Launch argument for screenshots only (`-demo waiting` or `-demo sending`): fake numbers, no server.
    func applyDemoIfRequested() {
        guard let demo = UserDefaults.standard.string(forKey: "demo") else { return }
        running = true
        libraryCount = 16450
        if demo == "sending" {
            sentFiles = 2381
            sentBytes = 23_700_000_000
            currentFile = "IMG_4821.HEIC"
            connections = 4
        }
    }

    func restartIfNeeded() {
        guard started, !running else { return }   // the old accept loop has ended, so its socket is free to close
        startListening()
    }

    private func startListening() {
        if listenFD >= 0 { close(listenFD); listenFD = -1 }
        running = false
        generation += 1
        let gen = generation

        let fd = socket(AF_INET, SOCK_STREAM, 0)
        guard fd >= 0 else { status = "Couldn't open a socket. Restart the app."; return }
        var yes: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &yes, socklen_t(MemoryLayout<Int32>.size))

        var addr = sockaddr_in()
        addr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        addr.sin_family = sa_family_t(AF_INET)
        addr.sin_port = Self.port.bigEndian
        addr.sin_addr.s_addr = inet_addr("127.0.0.1")
        let bound = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        guard bound == 0, Darwin.listen(fd, 16) == 0 else {
            close(fd)
            status = "Couldn't start (port busy). Close and reopen the app."
            running = false
            return
        }
        listenFD = fd
        running = true
        if !status.hasPrefix("Only") { status = "Ready. On your PC, open PhotoPull and click Transfer all." }

        let thread = Thread { [weak self] in
            while true {
                let client = accept(fd, nil, nil)
                if client < 0 {
                    if errno == EINTR { continue }
                    break
                }
                var one: Int32 = 1
                setsockopt(client, SOL_SOCKET, SO_NOSIGPIPE, &one, socklen_t(MemoryLayout<Int32>.size))
                let worker = Thread { self?.serve(client) }
                worker.stackSize = 1 << 20
                worker.start()
            }
            DispatchQueue.main.async {
                guard let self, self.generation == gen else { return }
                self.running = false
                self.status = "Stopped. Tap Start again."
            }
        }
        thread.start()
    }

    // MARK: - Connection handling

    private func serve(_ c: Int32) {
        DispatchQueue.main.async { self.connections += 1 }
        defer {
            close(c)
            DispatchQueue.main.async {
                self.connections -= 1
                if self.connections == 0 { self.currentFile = "" }
            }
        }
        while let line = readLine(c) {
            if line == "LIST" {
                guard sendList(c) else { return }
            } else if line.hasPrefix("GET\t") {
                let parts = line.split(separator: "\t", omittingEmptySubsequences: false)
                guard parts.count == 3, let index = Int(parts[2]) else { return }
                guard sendFile(c, id: String(parts[1]), index: index) else { return }
            } else {
                return
            }
        }
    }

    private func sendList(_ c: Int32) -> Bool {
        let options = PHFetchOptions()
        options.sortDescriptors = [NSSortDescriptor(key: "creationDate", ascending: true)]
        options.includeAssetSourceTypes = [.typeUserLibrary, .typeiTunesSynced]
        let result = PHAsset.fetchAssets(with: options)

        var items: [[String: Any]] = []
        var map: [String: PHAsset] = [:]
        result.enumerateObjects { asset, _, _ in
            map[asset.localIdentifier] = asset
            let resources = PHAssetResource.assetResources(for: asset)
            let main = resources.first { $0.type == .photo || $0.type == .video }?.originalFilename ?? "IMG"
            let stem = (main as NSString).deletingPathExtension
            let date = Int64((asset.creationDate ?? Date()).timeIntervalSince1970)
            for (i, r) in resources.enumerated() where Self.wanted.contains(r.type) {
                var name = r.originalFilename
                if Self.edited.contains(r.type) {
                    name = stem + "_edited." + (r.originalFilename as NSString).pathExtension
                }
                // Some items have no file name or extension; build one so the PC can save and open it.
                let ext = (name as NSString).pathExtension
                if ext.isEmpty || (name as NSString).deletingPathExtension.isEmpty {
                    let guessed = UTType(r.uniformTypeIdentifier)?.preferredFilenameExtension ?? "dat"
                    let base = (name as NSString).deletingPathExtension
                    name = (base.isEmpty ? "IMG_\(date)_\(i)" : base) + "." + (ext.isEmpty ? guessed : ext)
                }
                var size: Int64 = 0
                if r.responds(to: Selector(("fileSize"))), let n = r.value(forKey: "fileSize") as? NSNumber {
                    size = n.int64Value
                }
                items.append(["id": asset.localIdentifier, "r": i, "name": name, "date": date, "size": size])
            }
        }
        lock.lock(); assets = map; lock.unlock()
        let count = result.count
        DispatchQueue.main.async { self.libraryCount = count }

        guard let json = try? JSONSerialization.data(withJSONObject: items) else { return false }
        return writeU32(c, UInt32(json.count)) && writeData(c, json)
    }

    private func sendFile(_ c: Int32, id: String, index: Int) -> Bool {
        lock.lock(); var asset = assets[id]; lock.unlock()
        if asset == nil { asset = PHAsset.fetchAssets(withLocalIdentifiers: [id], options: nil).firstObject }
        guard let asset else { return sendError(c, "Photo no longer exists") }
        let resources = PHAssetResource.assetResources(for: asset)
        guard index >= 0, index < resources.count else { return sendError(c, "File no longer exists") }

        let name = resources[index].originalFilename
        DispatchQueue.main.async { self.currentFile = name }

        let options = PHAssetResourceRequestOptions()
        options.isNetworkAccessAllowed = false   // straight from the phone's storage, never iCloud

        let done = DispatchSemaphore(value: 0)
        var writeOK = true
        var failure: Error?
        var bytes: Int64 = 0
        var requestID: PHAssetResourceDataRequestID = 0
        requestID = PHAssetResourceManager.default().requestData(
            for: resources[index], options: options,
            dataReceivedHandler: { data in
                guard writeOK, !data.isEmpty else { return }
                if self.writeU32(c, UInt32(data.count)) && self.writeData(c, data) {
                    bytes += Int64(data.count)
                } else {
                    writeOK = false
                    PHAssetResourceManager.default().cancelDataRequest(requestID)
                }
            },
            completionHandler: { error in
                failure = error
                done.signal()
            })
        done.wait()

        guard writeOK else { return false }
        if let failure { return sendError(c, failure.localizedDescription) }
        let sent = bytes
        DispatchQueue.main.async {
            self.sentFiles += 1
            self.sentBytes += sent
        }
        return writeU32(c, 0)
    }

    // MARK: - Socket helpers

    private func sendError(_ c: Int32, _ message: String) -> Bool {
        let data = Data(message.utf8)
        return writeU32(c, 0xFFFF_FFFF) && writeU32(c, UInt32(data.count)) && writeData(c, data)
    }

    private func readLine(_ c: Int32) -> String? {
        var bytes = [UInt8]()
        var b: UInt8 = 0
        while true {
            let n = recv(c, &b, 1, 0)
            if n < 0 && errno == EINTR { continue }
            if n <= 0 { return nil }
            if b == 10 { break }
            bytes.append(b)
            if bytes.count > 8192 { return nil }
        }
        return String(decoding: bytes, as: UTF8.self)
    }

    private func writeAll(_ c: Int32, _ buf: UnsafeRawBufferPointer) -> Bool {
        guard let base = buf.baseAddress, buf.count > 0 else { return true }
        var offset = 0
        while offset < buf.count {
            let n = send(c, base + offset, buf.count - offset, 0)
            if n < 0 && errno == EINTR { continue }
            if n <= 0 { return false }
            offset += n
        }
        return true
    }

    private func writeData(_ c: Int32, _ data: Data) -> Bool {
        data.withUnsafeBytes { writeAll(c, $0) }
    }

    private func writeU32(_ c: Int32, _ value: UInt32) -> Bool {
        var be = value.bigEndian
        return withUnsafeBytes(of: &be) { writeAll(c, $0) }
    }
}
