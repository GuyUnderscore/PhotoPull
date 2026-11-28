import Foundation
import Photos
import UniformTypeIdentifiers

/// One file to copy: a resource (original photo, video, Live Photo video, edited version…) of one library item.
struct LibraryEntry {
    let id: String       // PHAsset.localIdentifier
    let index: Int       // position in PHAssetResource.assetResources(for:)
    let name: String
    let date: Int64      // capture date, seconds since 1970
    let size: Int64      // 0 when unknown

    var key: String { id + "\t" + String(index) }
}

/// The photo library as a flat list of files. Shared by the PC server and the drive copier so both name files the same way.
enum Library {
    /// Original files only, plus the edited version when a photo or video was edited.
    static let wanted: [PHAssetResourceType] = [
        .photo, .video, .pairedVideo, .alternatePhoto, .fullSizePhoto, .fullSizeVideo, .fullSizePairedVideo,
    ]
    static let edited: [PHAssetResourceType] = [.fullSizePhoto, .fullSizeVideo, .fullSizePairedVideo]

    static func load() -> (assets: [String: PHAsset], entries: [LibraryEntry], count: Int) {
        let options = PHFetchOptions()
        options.sortDescriptors = [NSSortDescriptor(key: "creationDate", ascending: true)]
        options.includeAssetSourceTypes = [.typeUserLibrary, .typeiTunesSynced]
        let result = PHAsset.fetchAssets(with: options)

        var entries: [LibraryEntry] = []
        var map: [String: PHAsset] = [:]
        result.enumerateObjects { asset, _, _ in
            map[asset.localIdentifier] = asset
            let resources = PHAssetResource.assetResources(for: asset)
            let main = resources.first { $0.type == .photo || $0.type == .video }?.originalFilename ?? "IMG"
            let stem = (main as NSString).deletingPathExtension
            let date = Int64((asset.creationDate ?? Date()).timeIntervalSince1970)
            for (i, r) in resources.enumerated() where wanted.contains(r.type) {
                var name = r.originalFilename
                if edited.contains(r.type) {
                    name = stem + "_edited." + (r.originalFilename as NSString).pathExtension
                }
                // Some items have no file name or extension; build one so the file can be saved and opened.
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
                entries.append(LibraryEntry(id: asset.localIdentifier, index: i, name: name, date: date, size: size))
            }
        }
        return (map, entries, result.count)
    }
}
