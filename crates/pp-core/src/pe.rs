use alloc::format;
use alloc::string::{String, ToString};
use alloc::vec;

pub const MAX_PE_SECTIONS: u16 = 96;
pub const EXPECTED_INITIAL_TARGET_FRAME_RATE: i32 = -1;
pub const SANE_MAX_READ_FPS: i32 = 1000;

pub const VERIFIED_UNITY_VERSIONS: &[&str] = &["2022.3.43f1"];

/// Byte signature in Unity 2022.3.x UnityPlayer.dll (.text) where Application.targetFrameRate
/// is loaded and divided into 1.0f. `None` = wildcard byte.
pub const PRIMARY_PATTERN: [Option<u8>; 49] = [
    Some(0x8B),
    Some(0x05),
    None,
    None,
    None,
    None,
    Some(0x0F),
    Some(0x5B),
    Some(0xC9),
    Some(0xF3),
    Some(0x0F),
    Some(0x59),
    Some(0x0D),
    None,
    None,
    None,
    None,
    Some(0xF3),
    Some(0x0F),
    Some(0x58),
    Some(0xC8),
    Some(0xF3),
    Some(0x0F),
    Some(0x11),
    Some(0x4B),
    Some(0x1C),
    Some(0x85),
    Some(0xC0),
    Some(0x7E),
    None,
    Some(0xF3),
    Some(0x0F),
    Some(0x10),
    Some(0x0D),
    None,
    None,
    None,
    None,
    Some(0x66),
    Some(0x0F),
    Some(0x6E),
    Some(0xC0),
    Some(0x0F),
    Some(0x5B),
    Some(0xC0),
    Some(0xF3),
    Some(0x0F),
    Some(0x5E),
    Some(0xC8),
];

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct PeScanResult {
    pub fps_rva: u32,
    pub image_size: u32,
    pub instruction_rva: u32,
}

pub trait ByteSource {
    fn len(&self) -> u64;
    fn is_empty(&self) -> bool {
        self.len() == 0
    }
    fn read_exact_at(&mut self, offset: u64, buf: &mut [u8]) -> bool;
}

pub struct SliceSource<'a>(pub &'a [u8]);

impl ByteSource for SliceSource<'_> {
    fn len(&self) -> u64 {
        self.0.len() as u64
    }

    fn read_exact_at(&mut self, offset: u64, buf: &mut [u8]) -> bool {
        let Ok(start) = usize::try_from(offset) else {
            return false;
        };
        let Some(end) = start.checked_add(buf.len()) else {
            return false;
        };
        if end > self.0.len() {
            return false;
        }
        buf.copy_from_slice(&self.0[start..end]);
        true
    }
}

fn read_u16(buf: &[u8], off: usize) -> u16 {
    u16::from_le_bytes([buf[off], buf[off + 1]])
}

fn read_u32(buf: &[u8], off: usize) -> u32 {
    u32::from_le_bytes([buf[off], buf[off + 1], buf[off + 2], buf[off + 3]])
}

fn read_i32(buf: &[u8], off: usize) -> i32 {
    i32::from_le_bytes([buf[off], buf[off + 1], buf[off + 2], buf[off + 3]])
}

pub fn normalize_unity_version_token(raw_version: &str) -> &str {
    let trimmed = raw_version.trim();
    if trimmed.is_empty() {
        return "";
    }
    if let Some(stop) = trimmed.find([' ', '\t', '('])
        && stop > 0
    {
        return trimmed[..stop].trim();
    }
    trimmed
}

pub fn is_verified_unity_version(unity_version: &str) -> bool {
    let token = normalize_unity_version_token(unity_version);
    if token.is_empty() {
        return false;
    }
    VERIFIED_UNITY_VERSIONS
        .iter()
        .any(|&v| token.eq_ignore_ascii_case(v))
}

pub fn verify_pe64_header<S: ByteSource>(src: &mut S) -> Result<(), String> {
    let file_len = src.len();
    if file_len < 0x100 {
        return Err("目标 PE 文件长度不足，非有效 PE 文件。".to_string());
    }
    let mut dos = [0u8; 0x40];
    if !src.read_exact_at(0, &mut dos) || dos[0] != b'M' || dos[1] != b'Z' {
        return Err("目标文件缺少有效的 DOS MZ 文件头。".to_string());
    }
    let pe_off = read_i32(&dos, 0x3C);
    if pe_off < 0x40 || (pe_off as u64).saturating_add(26) > file_len {
        return Err("目标 PE 文件头偏移无效。".to_string());
    }
    let mut pe_buf = [0u8; 26];
    if !src.read_exact_at(pe_off as u64, &mut pe_buf)
        || pe_buf[0] != b'P'
        || pe_buf[1] != b'E'
        || pe_buf[2] != 0
        || pe_buf[3] != 0
    {
        return Err("目标文件缺少有效的 PE\\0\\0 签名。".to_string());
    }
    let machine = read_u16(&pe_buf, 4);
    if machine != 0x8664 {
        return Err("目标文件非 64 位 AMD64 PE 模块。".to_string());
    }
    let num_sections = read_u16(&pe_buf, 6);
    let opt_header_size = read_u16(&pe_buf, 20);
    if num_sections == 0 || num_sections > MAX_PE_SECTIONS || opt_header_size < 0x70 {
        return Err("目标 PE 区段或可选头结构异常。".to_string());
    }
    let sec_table_end =
        (pe_off as u64) + 24 + (opt_header_size as u64) + (num_sections as u64) * 40;
    if sec_table_end > file_len {
        return Err("目标 PE 区段表超出文件范围。".to_string());
    }
    let opt_magic = read_u16(&pe_buf, 24);
    if opt_magic != 0x020B {
        return Err("目标文件非 PE32+ (64位) 模块。".to_string());
    }
    Ok(())
}

pub fn resolve_fps_rva_from_bytes(data: &[u8]) -> Result<PeScanResult, String> {
    let mut src = SliceSource(data);
    resolve_fps_rva_from_source(&mut src)
}

pub fn resolve_fps_rva_from_source<S: ByteSource>(src: &mut S) -> Result<PeScanResult, String> {
    let file_len = src.len();
    if file_len < 0x100 {
        return Err("UnityPlayer.dll 文件异常或长度不足。".to_string());
    }
    let mut dos = [0u8; 0x40];
    if !src.read_exact_at(0, &mut dos) {
        return Err("UnityPlayer.dll 文件异常或长度不足。".to_string());
    }
    if dos[0] != b'M' || dos[1] != b'Z' {
        return Err("无效的 PE 文件（缺少 MZ 文件头）。".to_string());
    }
    let pe_off = read_i32(&dos, 0x3C);
    if pe_off < 0x40 || (pe_off as u64).saturating_add(24) > file_len {
        return Err("无效的 PE 文件头。".to_string());
    }
    let mut coff = [0u8; 24];
    if !src.read_exact_at(pe_off as u64, &mut coff)
        || coff[0] != b'P'
        || coff[1] != b'E'
        || coff[2] != 0
        || coff[3] != 0
    {
        return Err("无效的 PE 文件头。".to_string());
    }
    let machine = read_u16(&coff, 4);
    if machine != 0x8664 {
        return Err(format!(
            "不支持的 PE 架构 (Machine=0x{machine:04X})，仅支持 64 位 AMD64。"
        ));
    }
    let num_sections = read_u16(&coff, 6);
    let opt_header_size = read_u16(&coff, 20);
    if num_sections == 0 || num_sections > MAX_PE_SECTIONS {
        return Err(format!("PE 区段数量异常 ({num_sections})，已拒绝解析。"));
    }
    let opt_header_off = (pe_off as u64) + 24;
    let sec_table_off = opt_header_off + (opt_header_size as u64);
    let sec_table_end = sec_table_off + (num_sections as u64) * 40;
    if opt_header_size < 0x70 || sec_table_end > file_len {
        return Err("PE 可选头或区段表超出文件范围。".to_string());
    }
    let header_rest_len = (sec_table_end - opt_header_off) as usize;
    let mut header_rest = vec![0u8; header_rest_len];
    if !src.read_exact_at(opt_header_off, &mut header_rest) {
        return Err("PE 可选头或区段表超出文件范围。".to_string());
    }
    let opt_magic = read_u16(&header_rest, 0);
    if opt_magic != 0x020B {
        return Err(format!(
            "不支持的 PE 可选头格式 (Magic=0x{opt_magic:04X})，仅支持 PE32+ (64位)。"
        ));
    }
    let parsed_image_size = read_u32(&header_rest, 0x38);
    if parsed_image_size < 0x1000 {
        return Err("PE 映像大小 (SizeOfImage) 无效。".to_string());
    }
    let size_of_headers = read_u32(&header_rest, 0x3C);
    if size_of_headers != 0
        && (size_of_headers > parsed_image_size || (size_of_headers as u64) < sec_table_end)
    {
        return Err("PE 头部大小 (SizeOfHeaders) 无效。".to_string());
    }

    let mut has_text = false;
    let mut has_data = false;
    let (mut text_va, mut text_vsize, mut text_raw, mut text_raw_size) = (0u32, 0u32, 0u32, 0u32);
    let (mut data_va, mut data_vsize, mut data_raw, mut data_raw_size) = (0u32, 0u32, 0u32, 0u32);

    for i in 0..num_sections as usize {
        let off = (opt_header_size as usize) + i * 40;
        let name_bytes = &header_rest[off..off + 8];
        let trimmed_len = name_bytes
            .iter()
            .position(|&b| b == 0)
            .unwrap_or(name_bytes.len());
        let name = &name_bytes[..trimmed_len];
        let vsize = read_u32(&header_rest, off + 8);
        let vaddr = read_u32(&header_rest, off + 12);
        let rsize = read_u32(&header_rest, off + 16);
        let raddr = read_u32(&header_rest, off + 20);
        if name == b".text" {
            if has_text {
                return Err("PE 文件包含重复的 .text 区段，已拒绝解析。".to_string());
            }
            has_text = true;
            text_va = vaddr;
            text_vsize = vsize;
            text_raw = raddr;
            text_raw_size = rsize;
        } else if name == b".data" {
            if has_data {
                return Err("PE 文件包含重复的 .data 区段，已拒绝解析。".to_string());
            }
            has_data = true;
            data_va = vaddr;
            data_vsize = vsize;
            data_raw = raddr;
            data_raw_size = rsize;
        }
    }

    let pat_len = PRIMARY_PATTERN.len() as u32;
    if !has_text
        || text_va < 0x1000
        || text_vsize < pat_len
        || (text_raw as u64) < sec_table_end
        || text_raw_size < pat_len
        || (text_raw as u64) + (text_raw_size as u64) > file_len
        || (text_va as u64) + (text_vsize as u64) > (parsed_image_size as u64)
        || text_raw_size > i32::MAX as u32
    {
        return Err("未能解析 UnityPlayer.dll 的有效 .text 区段。".to_string());
    }

    let scan_length = text_raw_size.min(text_vsize) as usize;
    if scan_length < PRIMARY_PATTERN.len() {
        return Err("UnityPlayer.dll 的 .text 有效扫描长度不足。".to_string());
    }

    if !has_data
        || data_va < 0x1000
        || data_vsize < 4
        || (data_raw as u64) < sec_table_end
        || data_raw_size < 4
        || (data_raw as u64) + (data_raw_size as u64) > file_len
        || (data_va as u64) + (data_vsize as u64) > (parsed_image_size as u64)
    {
        return Err("未能解析 UnityPlayer.dll 的有效 .data 区段，已拒绝写入。".to_string());
    }

    let text_vend = (text_va as u64) + (text_vsize as u64);
    let data_vend = (data_va as u64) + (data_vsize as u64);
    let text_rend = (text_raw as u64) + (text_raw_size as u64);
    let data_rend = (data_raw as u64) + (data_raw_size as u64);
    if !(text_vend <= data_va as u64 || data_vend <= text_va as u64)
        || !(text_rend <= data_raw as u64 || data_rend <= text_raw as u64)
    {
        return Err("PE .text 与 .data 区段存在重叠，已拒绝解析。".to_string());
    }

    let (match_idx, match_count, disp) =
        find_unique_pattern_in_source(src, text_raw as u64, scan_length, &PRIMARY_PATTERN);
    if match_count > 1 {
        return Err("匹配到多处帧率特征码（签名不唯一），为避免误写内存已拒绝定位。".to_string());
    }
    let Some(match_offset) = match_idx else {
        return Err("未匹配到帧率特征码（游戏可能已更新引擎版本，请查看仓库更新）。".to_string());
    };
    if match_offset + 6 > (text_raw as u64) + (scan_length as u64) {
        return Err("特征码指令偏移越界，已拒绝定位。".to_string());
    }

    let match_rva_u = (text_va as u64) + (match_offset - (text_raw as u64));
    let candidate_rva_signed = (match_rva_u as i64) + 6 + (disp as i64);
    if candidate_rva_signed <= 0 || candidate_rva_signed > (parsed_image_size as i64) - 4 {
        return Err("解析出的帧率变量 RVA 越界，已拒绝定位。".to_string());
    }
    let candidate_rva = candidate_rva_signed as u32;

    if candidate_rva < data_va || ((candidate_rva - data_va) as u64) + 4 > (data_vsize as u64) {
        return Err(format!(
            "解析出的地址 0x{candidate_rva:X} 不在 .data 区段范围内，已拒绝写入。"
        ));
    }

    let offset_in_data = (candidate_rva - data_va) as u64;
    if offset_in_data + 4 > (data_raw_size as u64) {
        return Err(format!(
            "解析出的地址 0x{candidate_rva:X} 超出 .data 原始文件范围，无法校验初始值，已拒绝写入。"
        ));
    }

    let file_offset = (data_raw as u64) + offset_in_data;
    if file_offset + 4 > file_len || file_offset > (i32::MAX as u64 - 4) {
        return Err(format!(
            "解析出的地址 0x{candidate_rva:X} 对应的文件偏移越界，已拒绝写入。"
        ));
    }

    let mut init_bytes = [0u8; 4];
    if !src.read_exact_at(file_offset, &mut init_bytes) {
        return Err(format!(
            "解析出的地址 0x{candidate_rva:X} 对应的文件偏移越界，已拒绝写入。"
        ));
    }
    let init_val = i32::from_le_bytes(init_bytes);
    if init_val != EXPECTED_INITIAL_TARGET_FRAME_RATE {
        return Err(format!(
            "定位到地址 0x{candidate_rva:X}，但初始值为 {init_val}（预期 -1），已中止写入以确保安全。"
        ));
    }

    Ok(PeScanResult {
        fps_rva: candidate_rva,
        image_size: parsed_image_size,
        instruction_rva: match_rva_u as u32,
    })
}

fn select_rare_anchor(pattern: &[Option<u8>]) -> Option<(usize, u8)> {
    // Prefer fixed bytes that are infrequent in x86-64 `.text` so `memchr`-style scanning skips
    // vast stretches without checking the remaining pattern bytes (e.g. avoids `0x8B` MOV / `0x48` REX.W).
    let mut best: Option<(usize, u8, u8)> = None;
    for (idx, opt) in pattern.iter().enumerate() {
        let Some(b) = *opt else { continue };
        let rank: u8 = match b {
            0x00 | 0xFF | 0xCC | 0x90 | 0x48 | 0x8B => 0,
            0x89 | 0x83 | 0x41 | 0x0F | 0xE8 | 0x01 | 0x24 | 0x4C | 0x74 | 0x75 => 1,
            _ => 2,
        };
        if best.is_none_or(|(_, _, br)| rank > br) {
            best = Some((idx, b, rank));
            if rank == 2 {
                break;
            }
        }
    }
    best.map(|(idx, b, _)| (idx, b))
}

pub fn find_unique_pattern_in_source<S: ByteSource>(
    src: &mut S,
    start_offset: u64,
    length: usize,
    pattern: &[Option<u8>],
) -> (Option<u64>, u32, i32) {
    if pattern.len() < 6 || length < pattern.len() {
        return (None, 0, 0);
    }
    let pat_len = pattern.len();
    let overlap = pat_len - 1;
    let buf_size = length.clamp(4096, 262_144);
    let mut buffer = vec![0u8; buf_size];
    let anchor = select_rare_anchor(pattern);

    let mut match_count = 0u32;
    let mut first_match = None;
    let mut displacement = 0i32;

    let mut remaining = length;
    let mut read_cursor = start_offset;
    let mut window_base = start_offset;
    let mut carry = 0usize;

    while remaining > 0 {
        let to_read = (buf_size - carry).min(remaining);
        if to_read == 0 || !src.read_exact_at(read_cursor, &mut buffer[carry..carry + to_read]) {
            // A partial scan can never establish uniqueness.
            return (None, 0, 0);
        }
        read_cursor += to_read as u64;
        remaining -= to_read;
        let valid = carry + to_read;
        if valid >= pat_len {
            let limit = valid - pat_len;
            let mut i = 0;
            while i <= limit {
                if let Some((a_off, a_byte)) = anchor {
                    match buffer[i + a_off..=limit + a_off]
                        .iter()
                        .position(|&b| b == a_byte)
                    {
                        Some(rel) => i += rel,
                        None => break,
                    }
                }
                let mut matched = true;
                for (j, exp_opt) in pattern.iter().enumerate() {
                    if let Some(exp) = *exp_opt
                        && buffer[i + j] != exp
                    {
                        matched = false;
                        break;
                    }
                }
                if matched {
                    match_count += 1;
                    if match_count == 1 {
                        first_match = Some(window_base + i as u64);
                        displacement = read_i32(&buffer, i + 2);
                    } else {
                        return (None, match_count, 0);
                    }
                }
                i += 1;
            }
        }
        if remaining == 0 {
            break;
        }
        if valid >= overlap {
            buffer.copy_within(valid - overlap..valid, 0);
            window_base += (valid - overlap) as u64;
            carry = overlap;
        } else {
            carry = valid;
        }
    }

    if match_count == 1 {
        (first_match, 1, displacement)
    } else {
        (None, match_count, 0)
    }
}

pub fn find_unique_pattern(data: &[u8], pattern: &[Option<u8>]) -> (Option<usize>, u32) {
    if pattern.is_empty() || data.len() < pattern.len() {
        return (None, 0);
    }
    let mut count = 0u32;
    let mut first_idx = None;
    let end = data.len() - pattern.len();
    for i in 0..=end {
        if let Some(b0) = pattern[0]
            && data[i] != b0
        {
            continue;
        }
        let mut ok = true;
        for j in 1..pattern.len() {
            if let Some(bj) = pattern[j]
                && data[i + j] != bj
            {
                ok = false;
                break;
            }
        }
        if ok {
            count += 1;
            if count == 1 {
                first_idx = Some(i);
            } else {
                return (None, count);
            }
        }
    }
    if count == 1 {
        (first_idx, 1)
    } else {
        (None, count)
    }
}

pub fn try_compute_target_address(module_base: i64, module_size: u32, fps_rva: u32) -> Option<u64> {
    if module_base <= 0 || module_size < 4 || fps_rva == 0 {
        return None;
    }
    if (fps_rva as u64) + 4 > (module_size as u64) {
        return None;
    }
    let addr = module_base.checked_add(fps_rva as i64)?;
    if addr <= 0 {
        return None;
    }
    let end = addr.checked_add(4)?;
    if end <= addr {
        return None;
    }
    Some(addr as u64)
}

#[cfg(test)]
mod tests {
    use super::*;
    use alloc::vec::Vec;

    fn build_synthetic_pe(init_val: i32, duplicate_pattern: bool) -> Vec<u8> {
        let mut pe = vec![0u8; 0x3000];
        pe[0] = b'M';
        pe[1] = b'Z';
        pe[0x3C..0x40].copy_from_slice(&0x80u32.to_le_bytes());
        // PE\0\0 + COFF
        pe[0x80..0x84].copy_from_slice(b"PE\0\0");
        pe[0x84..0x86].copy_from_slice(&0x8664u16.to_le_bytes());
        pe[0x86..0x88].copy_from_slice(&2u16.to_le_bytes()); // 2 sections
        pe[0x94..0x96].copy_from_slice(&0xF0u16.to_le_bytes()); // opt header size 240
        // Optional Header PE32+
        let opt = 0x98;
        pe[opt..opt + 2].copy_from_slice(&0x020Bu16.to_le_bytes());
        pe[opt + 0x38..opt + 0x3C].copy_from_slice(&0x4000u32.to_le_bytes()); // SizeOfImage
        pe[opt + 0x3C..opt + 0x40].copy_from_slice(&0x400u32.to_le_bytes()); // SizeOfHeaders
        // Section 0: .text VA=0x1000 VSize=0x1000 Raw=0x1000 RawSize=0x1000
        let s0 = opt + 0xF0;
        pe[s0..s0 + 5].copy_from_slice(b".text");
        pe[s0 + 8..s0 + 12].copy_from_slice(&0x1000u32.to_le_bytes());
        pe[s0 + 12..s0 + 16].copy_from_slice(&0x1000u32.to_le_bytes());
        pe[s0 + 16..s0 + 20].copy_from_slice(&0x1000u32.to_le_bytes());
        pe[s0 + 20..s0 + 24].copy_from_slice(&0x1000u32.to_le_bytes());
        // Section 1: .data VA=0x2000 VSize=0x1000 Raw=0x2000 RawSize=0x1000
        let s1 = s0 + 40;
        pe[s1..s1 + 5].copy_from_slice(b".data");
        pe[s1 + 8..s1 + 12].copy_from_slice(&0x1000u32.to_le_bytes());
        pe[s1 + 12..s1 + 16].copy_from_slice(&0x2000u32.to_le_bytes());
        pe[s1 + 16..s1 + 20].copy_from_slice(&0x1000u32.to_le_bytes());
        pe[s1 + 20..s1 + 24].copy_from_slice(&0x2000u32.to_le_bytes());

        // Write pattern at .text+0x20 (VA 0x1020), pointing to .data+0x100 (VA 0x2100)
        // disp = 0x2100 - (0x1020 + 6) = 0x10DA
        let write_pat = |buf: &mut [u8], pos: usize, disp: i32| {
            for (i, b) in PRIMARY_PATTERN.iter().enumerate() {
                buf[pos + i] = b.unwrap_or(0x11);
            }
            buf[pos + 2..pos + 6].copy_from_slice(&disp.to_le_bytes());
        };
        write_pat(&mut pe, 0x1020, 0x2100 - 0x1026);
        if duplicate_pattern {
            write_pat(&mut pe, 0x1200, 0x2100 - 0x1206);
        }
        pe[0x2100..0x2104].copy_from_slice(&init_val.to_le_bytes());
        pe
    }

    #[test]
    fn synthetic_pe_valid_duplicate_and_bad_init() {
        let valid = build_synthetic_pe(-1, false);
        let res = resolve_fps_rva_from_bytes(&valid).unwrap();
        assert_eq!(res.fps_rva, 0x2100);
        assert_eq!(res.instruction_rva, 0x1020);
        assert_eq!(res.image_size, 0x4000);

        let dup = build_synthetic_pe(-1, true);
        assert!(resolve_fps_rva_from_bytes(&dup).is_err());

        let bad_init = build_synthetic_pe(60, false);
        assert!(resolve_fps_rva_from_bytes(&bad_init).is_err());
    }

    #[test]
    fn target_address_bounds_and_unity_version() {
        assert_eq!(
            try_compute_target_address(0x1000_0000, 0x4000, 0x2100),
            Some(0x1000_2100)
        );
        assert_eq!(
            try_compute_target_address(0x1000_0000, 0x4000, 0x3FFD),
            None
        );
        assert_eq!(try_compute_target_address(i64::MAX - 2, 0x4000, 0x10), None);
        assert!(is_verified_unity_version("2022.3.43f1 (abcdef)"));
        assert!(!is_verified_unity_version("2022.3.99f1"));
    }

    #[test]
    fn rare_anchor_pattern_scan_handles_chunk_boundaries_and_ambiguity() {
        // Verify rare anchor skips leading `0x8B` in PRIMARY_PATTERN and selects a non-common byte.
        let anchor = select_rare_anchor(&PRIMARY_PATTERN).unwrap();
        assert_ne!(anchor.1, 0x8B);
        assert_eq!(PRIMARY_PATTERN[anchor.0], Some(anchor.1));

        // Place PRIMARY_PATTERN straddling the 256 KiB chunk boundary (offset 262_140).
        let boundary = 262_144usize;
        let mut buf = vec![0x8Bu8; boundary + 4096];
        let pos = boundary - 4;
        for (i, b) in PRIMARY_PATTERN.iter().enumerate() {
            buf[pos + i] = b.unwrap_or(0x42);
        }
        buf[pos + 2..pos + 6].copy_from_slice(&0x1234_5678i32.to_le_bytes());

        let mut src = SliceSource(&buf);
        let (found, count, disp) =
            find_unique_pattern_in_source(&mut src, 0, buf.len(), &PRIMARY_PATTERN);
        assert_eq!(found, Some(pos as u64));
        assert_eq!(count, 1);
        assert_eq!(disp, 0x1234_5678);

        // Adding a second copy past the boundary must report ambiguity (count=2, found=None).
        let pos2 = boundary + 512;
        for (i, b) in PRIMARY_PATTERN.iter().enumerate() {
            buf[pos2 + i] = b.unwrap_or(0x99);
        }
        let mut src2 = SliceSource(&buf);
        let (found2, count2, _) =
            find_unique_pattern_in_source(&mut src2, 0, buf.len(), &PRIMARY_PATTERN);
        assert_eq!(found2, None);
        assert_eq!(count2, 2);
    }
}

#[test]
fn incomplete_tail_invalidates_earlier_match() {
    struct Short;
    impl ByteSource for Short {
        fn len(&self) -> u64 {
            300000
        }
        fn read_exact_at(&mut self, off: u64, b: &mut [u8]) -> bool {
            if off != 0 {
                return false;
            }
            b[..6].copy_from_slice(&[1, 2, 3, 4, 5, 6]);
            true
        }
    }
    let pat = [1, 2, 3, 4, 5, 6].map(Some);
    assert_eq!(
        find_unique_pattern_in_source(&mut Short, 0, 300000, &pat),
        (None, 0, 0)
    );
}
