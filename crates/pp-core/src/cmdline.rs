use alloc::format;
use alloc::string::{String, ToString};
use alloc::vec::Vec;

pub const MAX_COMMAND_LINE_LENGTH: usize = 32767;

/// Quotes a single Windows command-line argument according to CommandLineToArgvW rules.
pub fn quote_command_line_argument(arg: &str) -> String {
    if arg.is_empty() {
        return "\"\"".to_string();
    }
    let needs_quotes = arg
        .chars()
        .any(|c| matches!(c, ' ' | '\t' | '\n' | '\x0B' | '"'));
    if !needs_quotes {
        return arg.to_string();
    }

    let mut out = String::with_capacity(arg.len() + 8);
    out.push('"');
    let mut backslashes = 0usize;

    for c in arg.chars() {
        if c == '\\' {
            backslashes += 1;
        } else if c == '"' {
            for _ in 0..(backslashes * 2 + 1) {
                out.push('\\');
            }
            out.push('"');
            backslashes = 0;
        } else {
            for _ in 0..backslashes {
                out.push('\\');
            }
            backslashes = 0;
            out.push(c);
        }
    }

    for _ in 0..(backslashes * 2) {
        out.push('\\');
    }
    out.push('"');
    out
}

/// Builds a safe Win32 CreateProcessW command line from an executable path and user launch arguments.
/// Rejects CR/LF/NUL injection and unmatched double quotes while preserving valid multi-argument syntax.
pub fn try_build_command_line(exe_path: &str, launch_args: &str) -> Result<String, String> {
    if exe_path.trim().is_empty() || exe_path.contains(['\r', '\n', '\0']) {
        return Err("可执行文件路径无效或包含非法控制字符。".to_string());
    }
    if launch_args.contains(['\r', '\n', '\0']) {
        return Err("启动参数包含非法的换行、回车或空字符，已拒绝启动。".to_string());
    }

    let mut parsed_args: Vec<String> = Vec::new();
    if !launch_args.trim().is_empty() {
        let chars: Vec<char> = launch_args.chars().collect();
        let len = chars.len();
        let mut i = 0;
        while i < len {
            while i < len && (chars[i] == ' ' || chars[i] == '\t') {
                i += 1;
            }
            if i >= len {
                break;
            }
            let mut arg_sb = String::new();
            let mut in_quotes = false;
            while i < len {
                let c = chars[i];
                if !in_quotes && (c == ' ' || c == '\t') {
                    break;
                }
                if c == '\\' {
                    let mut bs_count = 0usize;
                    while i + bs_count < len && chars[i + bs_count] == '\\' {
                        bs_count += 1;
                    }
                    if i + bs_count < len && chars[i + bs_count] == '"' {
                        for _ in 0..(bs_count / 2) {
                            arg_sb.push('\\');
                        }
                        if bs_count.is_multiple_of(2) {
                            i += bs_count;
                        } else {
                            arg_sb.push('"');
                            i += bs_count + 1;
                            continue;
                        }
                    } else {
                        for _ in 0..bs_count {
                            arg_sb.push('\\');
                        }
                        i += bs_count;
                        continue;
                    }
                }
                if chars[i] == '"' {
                    if !in_quotes {
                        in_quotes = true;
                        i += 1;
                    } else if i + 1 < len && chars[i + 1] == '"' {
                        arg_sb.push('"');
                        i += 2;
                    } else {
                        in_quotes = false;
                        i += 1;
                    }
                } else {
                    arg_sb.push(chars[i]);
                    i += 1;
                }
            }
            if in_quotes {
                return Err("启动参数中存在未闭合的双引号，请检查后重试。".to_string());
            }
            parsed_args.push(arg_sb);
        }
    }

    let mut cmd = quote_command_line_argument(exe_path.trim());
    for arg in &parsed_args {
        cmd.push(' ');
        cmd.push_str(&quote_command_line_argument(arg));
    }
    if cmd.encode_utf16().count() >= MAX_COMMAND_LINE_LENGTH {
        return Err(format!(
            "启动命令行总长度超出 Windows 上限 ({MAX_COMMAND_LINE_LENGTH} 字符)。"
        ));
    }
    Ok(cmd)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn quote_and_build_command_line() {
        assert_eq!(
            quote_command_line_argument(r"C:\My Games\PetitPlanet.exe"),
            r#""C:\My Games\PetitPlanet.exe""#
        );
        let cmd = try_build_command_line(
            r"C:\Program Files\Game\PetitPlanet.exe",
            r#"-popupwindow -logFile "D:\My Logs\a.txt""#,
        )
        .unwrap();
        assert_eq!(
            cmd,
            r#""C:\Program Files\Game\PetitPlanet.exe" -popupwindow -logFile "D:\My Logs\a.txt""#
        );
        assert!(try_build_command_line(r"C:\Game\PetitPlanet.exe", "-arg \"unclosed").is_err());
        assert!(try_build_command_line(r"C:\Game\PetitPlanet.exe", "-arg\n-evil").is_err());
    }
}
