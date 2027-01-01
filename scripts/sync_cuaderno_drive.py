from __future__ import annotations

import argparse
import hashlib
from pathlib import Path
import shutil
import sys

DEFAULT_DEST = r"H:\Mi unidad\Antigravity_Proyectos\AGUsageOverlay"
CANONICAL_FILES = (
    "AGENTS.md",
    "ESTADO_PROYECTO.md",
    "docs/cuaderno/PLAN_MAESTRO_Y_PROTOCOLO.md",
    "docs/cuaderno/IDEAS_Y_DECISIONES.md",
)
CHECKSUMS_NAME = "SHA256SUMS.txt"
UTF8_BOM = b"\xef\xbb\xbf"
FORBIDDEN_USER_PATH = "C:" + chr(92) + "Users" + chr(92)


class CanonicalFile:
    def __init__(
        self,
        rel_path: str,
        src_path: Path,
        dest_name: str,
        data: bytes,
        sha256: str,
        sync_line: str,
    ) -> None:
        self.rel_path = rel_path
        self.src_path = src_path
        self.dest_name = dest_name
        self.data = data
        self.sha256 = sha256
        self.sync_line = sync_line


def sha256_hex(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def resolve_repo_root() -> Path:
    return Path(__file__).resolve().parent.parent


def load_and_validate(repo_root: Path) -> tuple[list[CanonicalFile], str]:
    items: list[CanonicalFile] = []
    seen_names: set[str] = set()
    forbidden_lower = FORBIDDEN_USER_PATH.lower()

    for rel_path in CANONICAL_FILES:
        src_raw = repo_root / rel_path
        if src_raw.is_symlink():
            raise ValueError(f"Ruta origen es un enlace simbolico no permitido: {rel_path}")

        src_path = src_raw.resolve()
        try:
            src_path.relative_to(repo_root)
        except ValueError as exc:
            raise ValueError(f"Ruta origen fuera del repositorio: {rel_path}") from exc

        if not src_path.exists() or not src_path.is_file():
            raise ValueError(f"Archivo canonico inexistente o invalido: {rel_path}")

        dest_name = Path(rel_path).name
        if dest_name == CHECKSUMS_NAME or dest_name in seen_names:
            raise ValueError(f"Colision de nombre destino: {dest_name}")
        seen_names.add(dest_name)

        data = src_path.read_bytes()
        if data.startswith(UTF8_BOM):
            raise ValueError(f"BOM UTF-8 detectado en {rel_path}")

        try:
            text = data.decode("utf-8")
        except UnicodeDecodeError as exc:
            raise ValueError(f"UTF-8 invalido en {rel_path}: {exc}") from exc

        if b"\r" in data:
            raise ValueError(f"Saltos CRLF/CR detectados en {rel_path}; se requiere LF")

        if forbidden_lower in text.lower():
            raise ValueError(f"Ruta de usuario fija detectada ({FORBIDDEN_USER_PATH}) en {rel_path}")

        sync_lines = [line.strip() for line in text.splitlines() if line.startswith("Sync:")]
        if len(sync_lines) != 1:
            raise ValueError(
                f"Se esperaba exactamente 1 linea 'Sync:' en {rel_path}, encontradas: {len(sync_lines)}"
            )

        items.append(
            CanonicalFile(
                rel_path=rel_path,
                src_path=src_path,
                dest_name=dest_name,
                data=data,
                sha256=sha256_hex(data),
                sync_line=sync_lines[0],
            )
        )

    unique_sync = {item.sync_line for item in items}
    if len(unique_sync) != 1:
        details = "; ".join(f"{item.rel_path} => {item.sync_line}" for item in items)
        raise ValueError(f"Encabezados 'Sync:' inconsistentes: {details}")

    return items, items[0].sync_line


def build_checksums_bytes(items: list[CanonicalFile]) -> bytes:
    content = "".join(f"{item.sha256}  {item.dest_name}\n" for item in items)
    return content.encode("utf-8")


def validate_destination(dest_arg: Path, repo_root: Path, items: list[CanonicalFile]) -> Path:
    if dest_arg.is_symlink():
        raise ValueError(f"El destino no puede ser un enlace simbolico: {dest_arg}")

    dest_dir = dest_arg.resolve()
    if dest_dir == repo_root:
        raise ValueError("El destino no puede ser la raiz del propio repositorio")

    if dest_dir.exists() and not dest_dir.is_dir():
        raise ValueError(f"El destino existe y no es una carpeta: {dest_dir}")

    for item in items:
        target = dest_dir / item.dest_name
        if target.is_symlink():
            raise ValueError(f"Archivo destino es un enlace simbolico: {target}")
        if target.resolve().parent != dest_dir:
            raise ValueError(f"Archivo destino fuera de la carpeta objetivo: {target}")
        if target.resolve() == item.src_path:
            raise ValueError(f"Archivo destino coincide con el origen: {target}")

    checksums_target = dest_dir / CHECKSUMS_NAME
    if checksums_target.is_symlink():
        raise ValueError(f"Archivo checksums destino es un enlace simbolico: {checksums_target}")
    if checksums_target.resolve().parent != dest_dir:
        raise ValueError(f"Archivo checksums destino fuera de la carpeta objetivo: {checksums_target}")

    return dest_dir


def copy_and_verify(dest_dir: Path, items: list[CanonicalFile], checksums_bytes: bytes) -> str:
    dest_dir.mkdir(parents=True, exist_ok=True)
    checksums_sha = sha256_hex(checksums_bytes)

    for item in items:
        target = dest_dir / item.dest_name
        shutil.copyfile(item.src_path, target)

    checksums_target = dest_dir / CHECKSUMS_NAME
    checksums_target.write_bytes(checksums_bytes)

    for item in items:
        target = dest_dir / item.dest_name
        copied = target.read_bytes()
        copied_sha = sha256_hex(copied)
        if copied != item.data or copied_sha != item.sha256:
            raise RuntimeError(
                f"Verificacion SHA-256/byte fallida para {item.dest_name}: "
                f"esperado={item.sha256} ({len(item.data)} B), "
                f"obtenido={copied_sha} ({len(copied)} B)"
            )

    copied_sums = checksums_target.read_bytes()
    copied_sums_sha = sha256_hex(copied_sums)
    if copied_sums != checksums_bytes or copied_sums_sha != checksums_sha:
        raise RuntimeError(
            f"Verificacion SHA-256/byte fallida para {CHECKSUMS_NAME}: "
            f"esperado={checksums_sha} ({len(checksums_bytes)} B), "
            f"obtenido={copied_sums_sha} ({len(copied_sums)} B)"
        )

    return checksums_sha


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description=(
            "Valida los 4 archivos .md canonicos del repositorio y los espeja "
            "en la raiz del cuaderno en Google Drive junto con SHA256SUMS.txt."
        )
    )
    parser.add_argument(
        "--dest",
        default=DEFAULT_DEST,
        help=f"Carpeta destino del espejo (por defecto: {DEFAULT_DEST})",
    )
    parser.add_argument(
        "--dry-run",
        action="store_true",
        help="Valida y muestra lo que se copiaria sin crear carpetas ni escribir en destino.",
    )
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    repo_root = resolve_repo_root()
    dest_arg = Path(args.dest).expanduser()

    try:
        items, sync_line = load_and_validate(repo_root)
        checksums_bytes = build_checksums_bytes(items)
        checksums_sha = sha256_hex(checksums_bytes)
        dest_dir = validate_destination(dest_arg, repo_root, items)
    except Exception as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        return 1

    print(f"Repo: {repo_root}")
    print(f"Destino: {dest_dir}")
    print(sync_line)
    print(f"Validacion previa: OK ({len(items)} archivos canonicos)")

    for item in items:
        print(
            f"  - {item.rel_path} -> {item.dest_name} "
            f"({len(item.data)} bytes, sha256={item.sha256})"
        )
    print(f"  - {CHECKSUMS_NAME} ({len(checksums_bytes)} bytes, sha256={checksums_sha})")

    if args.dry_run:
        print("Modo: DRY-RUN (sin escritura en destino)")
        print("Contenido previsto de SHA256SUMS.txt:")
        sys.stdout.write(checksums_bytes.decode("utf-8"))
        return 0

    try:
        verified_sha = copy_and_verify(dest_dir, items, checksums_bytes)
    except Exception as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        return 1

    print(
        f"Sincronizacion completada y verificada byte a byte "
        f"(4 copias + {CHECKSUMS_NAME}, sha256={verified_sha})."
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
