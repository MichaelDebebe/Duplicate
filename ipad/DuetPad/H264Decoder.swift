import AVFoundation
import CoreMedia

/// Turns Annex-B H.264 access units into CMSampleBuffers that
/// AVSampleBufferDisplayLayer can decode (hardware decoding, very low latency).
final class H264Decoder {
    var onSampleBuffer: ((CMSampleBuffer) -> Void)?

    private var sps: Data?
    private var pps: Data?
    private var format: CMVideoFormatDescription?

    func reset() {
        sps = nil; pps = nil; format = nil
    }

    func decode(accessUnit: Data) {
        var slices: [Data] = []
        for nal in Self.splitNALUnits(accessUnit) {
            guard let header = nal.first else { continue }
            switch header & 0x1F {
            case 7: if nal != sps { sps = nal; format = nil }
            case 8: if nal != pps { pps = nal; format = nil }
            case 1, 5, 6: slices.append(nal) // slices and SEI
            default: break
            }
        }
        if format == nil, let sps, let pps { format = Self.makeFormat(sps: sps, pps: pps) }
        guard let format, slices.contains(where: { ($0.first ?? 0) & 0x1F != 6 }) else { return }

        // AVCC: every NAL unit is prefixed with its 4-byte big-endian length.
        var avcc = Data()
        for nal in slices {
            avcc.appendBE(UInt32(nal.count))
            avcc.append(nal)
        }
        if let sample = Self.makeSampleBuffer(avcc, format: format) { onSampleBuffer?(sample) }
    }

    private static func makeFormat(sps: Data, pps: Data) -> CMVideoFormatDescription? {
        var format: CMVideoFormatDescription?
        let status = sps.withUnsafeBytes { spsBuf in
            pps.withUnsafeBytes { ppsBuf -> OSStatus in
                let pointers = [spsBuf.bindMemory(to: UInt8.self).baseAddress!,
                                ppsBuf.bindMemory(to: UInt8.self).baseAddress!]
                let sizes = [sps.count, pps.count]
                return CMVideoFormatDescriptionCreateFromH264ParameterSets(
                    allocator: kCFAllocatorDefault, parameterSetCount: 2,
                    parameterSetPointers: pointers, parameterSetSizes: sizes,
                    nalUnitHeaderLength: 4, formatDescriptionOut: &format)
            }
        }
        return status == noErr ? format : nil
    }

    private static func makeSampleBuffer(_ data: Data, format: CMVideoFormatDescription) -> CMSampleBuffer? {
        var block: CMBlockBuffer?
        guard CMBlockBufferCreateWithMemoryBlock(
            allocator: kCFAllocatorDefault, memoryBlock: nil, blockLength: data.count,
            blockAllocator: kCFAllocatorDefault, customBlockSource: nil, offsetToData: 0,
            dataLength: data.count, flags: 0, blockBufferOut: &block) == noErr, let block else { return nil }
        let copied = data.withUnsafeBytes {
            CMBlockBufferReplaceDataBytes(with: $0.baseAddress!, blockBuffer: block, offsetIntoDestination: 0, dataLength: data.count)
        }
        guard copied == noErr else { return nil }

        var sample: CMSampleBuffer?
        var size = data.count
        guard CMSampleBufferCreateReady(
            allocator: kCFAllocatorDefault, dataBuffer: block, formatDescription: format,
            sampleCount: 1, sampleTimingEntryCount: 0, sampleTimingArray: nil,
            sampleSizeEntryCount: 1, sampleSizeArray: &size, sampleBufferOut: &sample) == noErr,
              let sample else { return nil }

        // No timestamps: show every frame as soon as it is decoded.
        if let attachments = CMSampleBufferGetSampleAttachmentsArray(sample, createIfNecessary: true),
           CFArrayGetCount(attachments) > 0 {
            let dict = unsafeBitCast(CFArrayGetValueAtIndex(attachments, 0), to: CFMutableDictionary.self)
            CFDictionarySetValue(dict,
                                 Unmanaged.passUnretained(kCMSampleAttachmentKey_DisplayImmediately).toOpaque(),
                                 Unmanaged.passUnretained(kCFBooleanTrue).toOpaque())
        }
        return sample
    }

    /// Splits an Annex-B buffer on 00 00 01 / 00 00 00 01 start codes.
    static func splitNALUnits(_ data: Data) -> [Data] {
        let bytes = [UInt8](data)
        var units: [Data] = []
        var start = -1
        var i = 0
        while i + 2 < bytes.count {
            if bytes[i] == 0, bytes[i + 1] == 0, bytes[i + 2] == 1 {
                if start >= 0 {
                    var end = i
                    if end > start, bytes[end - 1] == 0 { end -= 1 } // 4-byte start code
                    if end > start { units.append(Data(bytes[start..<end])) }
                }
                i += 3
                start = i
            } else {
                i += 1
            }
        }
        if start >= 0, start < bytes.count { units.append(Data(bytes[start...])) }
        return units
    }
}
