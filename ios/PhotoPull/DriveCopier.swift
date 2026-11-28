import Foundation
import Photos

/// Copies the whole library to a folder the user picked in Files — e.g. a USB drive plugged into the iPhone. No PC needed.
/// Same file names and the same "already copied" list format as the PC app, so a run can be stopped and resumed.
final class DriveCopier: ObservableObject {
    @Published var running = false
    @Published var finished = false
    @Published var total = 0
    @Published var done = 0
    @Published var failed = 0
    @Published var bytes: Int64 = 0
    @Published var current = ""
    @Published var message = ""
    @Published var folderName = ""

    private var cancel = false
    private var startedAt = Date()

    var elapsed: TimeInterval { Date().timeIntervalSince(startedAt) }

    func stop() { cancel = true }

    func start(folder: URL) {
        guard !running else { return }
        running = true
        finished = false
        cancel = false
        total = 0; done = 0; failed = 0; bytes = 0
        current = ""
        message = "Reading your photo library…"
        folderName = folder.lastPathComponent
        startedAt = Date()

        PHPhotoLibrary.requestAuthorization(for: .readWrite) { auth in
            guard auth == .authorized || auth == .limited else {
                DispatchQueue.main.async {
                    self.running = false
                    self.message = "Photos access is off. Turn it on in Settings → Privacy & Security → Photos → PhotoPull → Full Access."
                }
                return
            }
            let thread = Thread { self.run(folder: folder) }
            thread.stackSize = 1 << 20
            thread.start()
        }
    }

    private func ui(_ block: @escaping () -> Void) { DispatchQueue.main.async(execute: block) }

    private func run(folder: URL) {
        let scoped = folder.startAccessingSecurityScopedResource()
        defer { if scoped { folder.stopAccessingSecurityScopedResource() } }
        let fm = FileManager.default

        // Files finished on an earlier run (same format as the PC app's list).
        let manifestURL = folder.appendingPathComponent(".photopull-done.txt")
        let doneKeys = Set(((try? String(contentsOf: manifestURL, encoding: .utf8)) ?? "")
            .split(whereSeparator: \.isNewline).map(String.init))
        if !fm.fileExists(atPath: manifestURL.path) { fm.createFile(atPath: manifestURL.path, contents: nil) }
        guard let manifest = try? FileHandle(forWritingTo: manifestURL) else {
            finish("Can't write to “\(folder.lastPathComponent)”. Pick a folder on a drive formatted exFAT, FAT32 or APFS (not NTFS).")
            return
        }
        defer { try? manifest.close() }
        _ = try? manifest.seekToEnd()

        // Half-written files from a run that was stopped.
        for name in (try? fm.contentsOfDirectory(atPath: folder.path)) ?? [] where name.hasSuffix(".part") {
            try? fm.removeItem(at: folder.appendingPathComponent(name))
        }

        let library = Library.load()
        let todo = library.entries.filter { !doneKeys.contains($0.key) }
        let alreadyCopied = library.entries.count - todo.count
        ui {
            self.total = todo.count
            self.message = alreadyCopied > 0 ? "\(alreadyCopied.formatted()) files were already copied." : ""
        }
        if todo.isEmpty { finish("Everything is already on the drive."); return }

        let options = PHAssetResourceRequestOptions()
        options.isNetworkAccessAllowed = false   // straight from the phone's storage, never iCloud
        var copied = 0, failed = 0
        var lastError = ""

        for entry in todo {
            if cancel { break }
            guard let asset = library.assets[entry.id] else { failed += 1; continue }
            let resources = PHAssetResource.assetResources(for: asset)
            guard entry.index < resources.count else { failed += 1; continue }
            ui { self.current = entry.name }

            guard let target = uniqueURL(in: folder, name: entry.name, size: entry.size) else {
                // An identical file is already there.
                manifest.write(Data((entry.key + "\n").utf8))
                copied += 1
                ui { self.done += 1 }
                continue
            }
            let part = target.appendingPathExtension("part")
            let sem = DispatchSemaphore(value: 0)
            var error: Error?
            PHAssetResourceManager.default().writeData(for: resources[entry.index], toFile: part, options: options) { e in
                error = e
                sem.signal()
            }
            sem.wait()

            if let error {
                try? fm.removeItem(at: part)
                failed += 1
                lastError = error.localizedDescription
                ui { self.failed += 1; self.done += 1 }
                continue
            }
            do {
                try fm.moveItem(at: part, to: target)
            } catch {
                try? fm.removeItem(at: part)
                failed += 1
                lastError = error.localizedDescription
                ui { self.failed += 1; self.done += 1 }
                continue
            }
            let date = Date(timeIntervalSince1970: TimeInterval(entry.date))
            try? fm.setAttributes([.modificationDate: date, .creationDate: date], ofItemAtPath: target.path)
            let size = (try? fm.attributesOfItem(atPath: target.path)[.size] as? NSNumber)?.int64Value ?? entry.size
            manifest.write(Data((entry.key + "\n").utf8))
            copied += 1
            ui { self.done += 1; self.bytes += size }
        }

        if cancel {
            finish("Paused after \(copied.formatted()) files. Tap Copy to a drive and pick the same folder to continue.")
        } else if failed > 0 {
            finish("Copied \(copied.formatted()) files. \(failed.formatted()) couldn't be copied (\(lastError)).")
        } else {
            finish("All done. Copied \(copied.formatted()) files.")
        }
    }

    private func finish(_ text: String) {
        ui {
            self.running = false
            self.finished = true
            self.current = ""
            self.message = text
        }
    }

    /// A free name in `folder`; nil when a file with that name and the same size is already there.
    private func uniqueURL(in folder: URL, name: String, size: Int64) -> URL? {
        let fm = FileManager.default
        let stem = (name as NSString).deletingPathExtension
        let ext = (name as NSString).pathExtension
        for i in 0... {
            let candidate = i == 0 ? name : "\(stem) (\(i))" + (ext.isEmpty ? "" : ".\(ext)")
            let url = folder.appendingPathComponent(candidate)
            guard fm.fileExists(atPath: url.path) else { return url }
            if size > 0, let existing = (try? fm.attributesOfItem(atPath: url.path)[.size] as? NSNumber)?.int64Value, existing == size {
                return nil
            }
        }
        return nil
    }
}
