namespace DailyNotes.Infrastructure.Persistence;

/// <summary>
/// DDL 100% compatível com o schema SQLite do projeto Python (<c>database/schema.py</c>):
/// 16 tabelas físicas, 3 tabelas virtuais FTS5, 28 índices e 11 triggers.
/// </summary>
internal static class DatabaseSchemaSql
{
    public const string CoreTablesDdl = """
        CREATE TABLE IF NOT EXISTS users (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            username TEXT UNIQUE NOT NULL COLLATE NOCASE,
            full_name TEXT NOT NULL,
            password_hash TEXT NOT NULL,
            cpf_hash TEXT DEFAULT NULL,
            cpf_lookup_digest TEXT DEFAULT NULL,
            cpf_last2 TEXT NOT NULL DEFAULT '',
            role TEXT NOT NULL DEFAULT 'user',
            can_view_all_diaries INTEGER NOT NULL DEFAULT 0,
            is_active INTEGER NOT NULL DEFAULT 1,
            theme_preference TEXT NOT NULL DEFAULT 'dark',
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS password_recovery_attempts (
            attempt_key TEXT PRIMARY KEY,
            failed_count INTEGER NOT NULL DEFAULT 0,
            first_failed_at REAL NOT NULL DEFAULT 0,
            locked_until REAL NOT NULL DEFAULT 0,
            updated_at TEXT NOT NULL DEFAULT ''
        );

        CREATE TABLE IF NOT EXISTS diaries (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            user_id INTEGER NOT NULL,
            entry_date TEXT NOT NULL,
            content TEXT NOT NULL DEFAULT '',
            content_normalized TEXT NOT NULL DEFAULT '',
            formatting_json TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            FOREIGN KEY(user_id) REFERENCES users(id) ON DELETE CASCADE,
            CONSTRAINT uq_user_entry_date UNIQUE(user_id, entry_date)
        );

        CREATE TABLE IF NOT EXISTS note_folders (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            user_id INTEGER NOT NULL,
            parent_id INTEGER DEFAULT NULL,
            name TEXT NOT NULL,
            name_normalized TEXT NOT NULL DEFAULT '',
            ignore_in_search INTEGER NOT NULL DEFAULT 0,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            FOREIGN KEY(user_id) REFERENCES users(id) ON DELETE CASCADE,
            FOREIGN KEY(parent_id) REFERENCES note_folders(id) ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS notes (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            user_id INTEGER NOT NULL,
            folder_id INTEGER DEFAULT NULL,
            title TEXT NOT NULL,
            title_normalized TEXT NOT NULL DEFAULT '',
            content TEXT NOT NULL DEFAULT '',
            content_normalized TEXT NOT NULL DEFAULT '',
            formatting_json TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            FOREIGN KEY(user_id) REFERENCES users(id) ON DELETE CASCADE,
            FOREIGN KEY(folder_id) REFERENCES note_folders(id) ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS custom_dictionary (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            word TEXT UNIQUE NOT NULL COLLATE NOCASE,
            created_at TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS import_history (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            user_id INTEGER NOT NULL,
            filename TEXT NOT NULL,
            file_path TEXT NOT NULL DEFAULT '',
            entry_date TEXT NOT NULL DEFAULT '',
            target_type TEXT NOT NULL DEFAULT 'note',
            folder_id INTEGER DEFAULT NULL,
            folder_name TEXT NOT NULL DEFAULT '',
            note_id INTEGER DEFAULT NULL,
            imported_at TEXT NOT NULL,
            FOREIGN KEY(user_id) REFERENCES users(id) ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS backup_settings (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            enabled INTEGER NOT NULL DEFAULT 0,
            target_dir TEXT NOT NULL DEFAULT '',
            schedule_date TEXT NOT NULL DEFAULT '',
            schedule_time TEXT NOT NULL DEFAULT '18:00',
            repeat_daily INTEGER NOT NULL DEFAULT 1,
            retention_days INTEGER NOT NULL DEFAULT 7,
            last_run_at TEXT NOT NULL DEFAULT '',
            last_backup_file TEXT NOT NULL DEFAULT '',
            updated_at TEXT NOT NULL DEFAULT ''
        );

        CREATE TABLE IF NOT EXISTS login_credentials (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            remember_enabled INTEGER NOT NULL DEFAULT 0,
            username TEXT NOT NULL DEFAULT '',
            password_protected TEXT NOT NULL DEFAULT '',
            updated_at TEXT NOT NULL DEFAULT ''
        );

        CREATE TABLE IF NOT EXISTS schedules (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            user_id INTEGER NOT NULL,
            title TEXT NOT NULL,
            title_normalized TEXT NOT NULL DEFAULT '',
            content TEXT NOT NULL DEFAULT '',
            schedule_date TEXT NOT NULL,
            schedule_time TEXT NOT NULL,
            status TEXT NOT NULL DEFAULT 'pendente',
            priority TEXT NOT NULL DEFAULT 'normal',
            repeat_interval TEXT NOT NULL DEFAULT 'none',
            notified_at TEXT DEFAULT NULL,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            FOREIGN KEY(user_id) REFERENCES users(id) ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS tarefas (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            user_id INTEGER NOT NULL,
            title TEXT NOT NULL,
            title_normalized TEXT NOT NULL DEFAULT '',
            description TEXT NOT NULL DEFAULT '',
            description_normalized TEXT NOT NULL DEFAULT '',
            start_date TEXT NOT NULL DEFAULT '',
            due_date TEXT NOT NULL DEFAULT '',
            due_time TEXT NOT NULL DEFAULT '',
            priority TEXT NOT NULL DEFAULT 'media',
            status TEXT NOT NULL DEFAULT 'pendente',
            category TEXT NOT NULL DEFAULT '',
            category_normalized TEXT NOT NULL DEFAULT '',
            reminder_enabled INTEGER NOT NULL DEFAULT 0,
            completed_at TEXT DEFAULT NULL,
            legacy_schedule_id INTEGER DEFAULT NULL,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            FOREIGN KEY(user_id) REFERENCES users(id) ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS historico_tarefas (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            task_id INTEGER NOT NULL,
            status_at_time TEXT NOT NULL DEFAULT 'pendente',
            note TEXT NOT NULL,
            note_normalized TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL,
            FOREIGN KEY(task_id) REFERENCES tarefas(id) ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS lembretes_tarefas (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            task_id INTEGER NOT NULL,
            reminder_type TEXT NOT NULL DEFAULT 'custom',
            remind_date TEXT NOT NULL DEFAULT '',
            remind_time TEXT NOT NULL DEFAULT '09:00',
            advance_minutes INTEGER NOT NULL DEFAULT 0,
            repeat_interval TEXT NOT NULL DEFAULT 'none',
            is_active INTEGER NOT NULL DEFAULT 1,
            is_sent INTEGER NOT NULL DEFAULT 0,
            last_notified_date TEXT DEFAULT NULL,
            notified_at TEXT DEFAULT NULL,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            FOREIGN KEY(task_id) REFERENCES tarefas(id) ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS note_images (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            relative_path TEXT UNIQUE NOT NULL,
            original_name TEXT NOT NULL DEFAULT '',
            file_hash TEXT NOT NULL,
            mime_type TEXT NOT NULL DEFAULT 'image/png',
            file_size INTEGER NOT NULL DEFAULT 0,
            width INTEGER NOT NULL DEFAULT 0,
            height INTEGER NOT NULL DEFAULT 0,
            created_at TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS note_image_links (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            image_id INTEGER NOT NULL,
            owner_type TEXT NOT NULL,
            owner_id INTEGER NOT NULL,
            position_index TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL,
            FOREIGN KEY(image_id) REFERENCES note_images(id) ON DELETE CASCADE,
            CONSTRAINT uq_image_owner UNIQUE(image_id, owner_type, owner_id)
        );

        CREATE TABLE IF NOT EXISTS CONFIGURACOES (
            ID INTEGER PRIMARY KEY AUTOINCREMENT,
            USER_ID INTEGER UNIQUE NOT NULL,
            TEMA TEXT NOT NULL DEFAULT 'claro',
            COR_FUNDO TEXT NOT NULL DEFAULT '#F8FAFC',
            COR_PAINEL TEXT NOT NULL DEFAULT '#FFFFFF',
            COR_MENU TEXT NOT NULL DEFAULT '#F1F5F9',
            COR_BOTAO TEXT NOT NULL DEFAULT '#E2E8F0',
            COR_TEXTO TEXT NOT NULL DEFAULT '#0F172A',
            COR_DESTAQUE TEXT NOT NULL DEFAULT '#2563EB',
            COR_BORDA TEXT NOT NULL DEFAULT '#CBD5E1',
            FONTE_GERAL TEXT NOT NULL DEFAULT 'Segoe UI',
            TAMANHO_FONTE INTEGER NOT NULL DEFAULT 13,
            ESTILO_FONTE_GERAL TEXT NOT NULL DEFAULT 'normal',
            FONTE_ANOTACAO TEXT NOT NULL DEFAULT 'Segoe UI',
            TAMANHO_FONTE_ANOTACAO INTEGER NOT NULL DEFAULT 15,
            ESTILO_FONTE_ANOTACAO TEXT NOT NULL DEFAULT 'normal',
            TAMANHO_FONTE_MENU INTEGER NOT NULL DEFAULT 13,
            FOTO_PERFIL TEXT NOT NULL DEFAULT '',
            MENU_RECOLHIDO INTEGER NOT NULL DEFAULT 0,
            DATA_ALTERACAO TEXT NOT NULL DEFAULT '',
            FOREIGN KEY(USER_ID) REFERENCES users(id) ON DELETE CASCADE
        );
        """;

    public const string IndexesAndImageTriggersDdl = """
        DROP INDEX IF EXISTS idx_diaries_content_norm;

        CREATE UNIQUE INDEX IF NOT EXISTS idx_users_cpf_lookup_unique
            ON users(cpf_lookup_digest)
            WHERE cpf_lookup_digest IS NOT NULL AND cpf_lookup_digest != '';

        CREATE INDEX IF NOT EXISTS idx_diaries_user_date ON diaries(user_id, entry_date);
        CREATE INDEX IF NOT EXISTS idx_diaries_date ON diaries(entry_date);
        CREATE INDEX IF NOT EXISTS idx_diaries_user ON diaries(user_id);

        CREATE INDEX IF NOT EXISTS idx_note_folders_user ON note_folders(user_id);
        CREATE INDEX IF NOT EXISTS idx_note_folders_parent ON note_folders(parent_id);
        CREATE INDEX IF NOT EXISTS idx_notes_user ON notes(user_id);
        CREATE INDEX IF NOT EXISTS idx_notes_folder ON notes(folder_id);
        CREATE INDEX IF NOT EXISTS idx_notes_title_norm ON notes(user_id, title_normalized);
        CREATE INDEX IF NOT EXISTS idx_notes_user_updated ON notes(user_id, updated_at);
        CREATE INDEX IF NOT EXISTS idx_notes_updated ON notes(updated_at);

        CREATE INDEX IF NOT EXISTS idx_schedules_user_status ON schedules(user_id, status);
        CREATE INDEX IF NOT EXISTS idx_schedules_datetime ON schedules(schedule_date, schedule_time);
        CREATE INDEX IF NOT EXISTS idx_schedules_user_date ON schedules(user_id, schedule_date);
        CREATE INDEX IF NOT EXISTS idx_schedules_title_norm ON schedules(user_id, title_normalized);

        CREATE INDEX IF NOT EXISTS idx_tarefas_user_status ON tarefas(user_id, status);
        CREATE INDEX IF NOT EXISTS idx_tarefas_user_due ON tarefas(user_id, due_date, due_time);
        CREATE INDEX IF NOT EXISTS idx_tarefas_user_priority ON tarefas(user_id, priority);
        CREATE INDEX IF NOT EXISTS idx_tarefas_user_updated ON tarefas(user_id, updated_at);
        CREATE INDEX IF NOT EXISTS idx_tarefas_user_title_norm ON tarefas(user_id, title_normalized);
        CREATE UNIQUE INDEX IF NOT EXISTS idx_tarefas_legacy_schedule
            ON tarefas(legacy_schedule_id)
            WHERE legacy_schedule_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS idx_historico_tarefas_task ON historico_tarefas(task_id, created_at, id);
        CREATE INDEX IF NOT EXISTS idx_lembretes_tarefas_task ON lembretes_tarefas(task_id);
        CREATE INDEX IF NOT EXISTS idx_lembretes_tarefas_active ON lembretes_tarefas(is_active, is_sent, reminder_type);

        CREATE INDEX IF NOT EXISTS idx_note_images_hash ON note_images(file_hash);
        CREATE INDEX IF NOT EXISTS idx_note_image_links_owner ON note_image_links(owner_type, owner_id);
        CREATE INDEX IF NOT EXISTS idx_note_image_links_image ON note_image_links(image_id);

        CREATE UNIQUE INDEX IF NOT EXISTS idx_configuracoes_user_id ON CONFIGURACOES(USER_ID);

        CREATE TRIGGER IF NOT EXISTS trg_diaries_img_ad AFTER DELETE ON diaries
        BEGIN
            DELETE FROM note_image_links WHERE owner_type = 'diary' AND owner_id = old.id;
        END;

        CREATE TRIGGER IF NOT EXISTS trg_notes_img_ad AFTER DELETE ON notes
        BEGIN
            DELETE FROM note_image_links WHERE owner_type = 'note' AND owner_id = old.id;
        END;
        """;

    public const string Fts5StandardDdl = """
        CREATE VIRTUAL TABLE IF NOT EXISTS diaries_fts USING fts5(
            diary_id UNINDEXED,
            content,
            tokenize='unicode61 remove_diacritics 2'
        );

        CREATE TRIGGER IF NOT EXISTS trg_diaries_ai AFTER INSERT ON diaries
        BEGIN
            INSERT INTO diaries_fts(diary_id, content) VALUES (new.id, new.content);
        END;

        CREATE TRIGGER IF NOT EXISTS trg_diaries_ad AFTER DELETE ON diaries
        BEGIN
            DELETE FROM diaries_fts WHERE diary_id = old.id;
        END;

        CREATE TRIGGER IF NOT EXISTS trg_diaries_au AFTER UPDATE OF content ON diaries
        BEGIN
            DELETE FROM diaries_fts WHERE diary_id = old.id;
            INSERT INTO diaries_fts(diary_id, content) VALUES (new.id, new.content);
        END;
        """;

    public const string Fts5TrigramDdl = """
        CREATE VIRTUAL TABLE IF NOT EXISTS diaries_fts_trigram USING fts5(
            diary_id UNINDEXED,
            content_norm,
            tokenize='trigram'
        );

        CREATE TRIGGER IF NOT EXISTS trg_diaries_tri_ai AFTER INSERT ON diaries
        BEGIN
            INSERT INTO diaries_fts_trigram(diary_id, content_norm)
            VALUES (new.id, new.content_normalized);
        END;

        CREATE TRIGGER IF NOT EXISTS trg_diaries_tri_ad AFTER DELETE ON diaries
        BEGIN
            DELETE FROM diaries_fts_trigram WHERE diary_id = old.id;
        END;

        CREATE TRIGGER IF NOT EXISTS trg_diaries_tri_au AFTER UPDATE OF content_normalized ON diaries
        BEGIN
            DELETE FROM diaries_fts_trigram WHERE diary_id = old.id;
            INSERT INTO diaries_fts_trigram(diary_id, content_norm)
            VALUES (new.id, new.content_normalized);
        END;

        CREATE VIRTUAL TABLE IF NOT EXISTS notes_fts_trigram USING fts5(
            note_id UNINDEXED,
            title_norm,
            content_norm,
            tokenize='trigram'
        );

        CREATE TRIGGER IF NOT EXISTS trg_notes_tri_ai AFTER INSERT ON notes
        BEGIN
            INSERT INTO notes_fts_trigram(note_id, title_norm, content_norm)
            VALUES (new.id, new.title_normalized, new.content_normalized);
        END;

        CREATE TRIGGER IF NOT EXISTS trg_notes_tri_ad AFTER DELETE ON notes
        BEGIN
            DELETE FROM notes_fts_trigram WHERE note_id = old.id;
        END;

        CREATE TRIGGER IF NOT EXISTS trg_notes_tri_au AFTER UPDATE OF title_normalized, content_normalized ON notes
        BEGIN
            DELETE FROM notes_fts_trigram WHERE note_id = old.id;
            INSERT INTO notes_fts_trigram(note_id, title_norm, content_norm)
            VALUES (new.id, new.title_normalized, new.content_normalized);
        END;
        """;
}
