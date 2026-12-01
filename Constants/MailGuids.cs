namespace IPS_Notif.Constants
{
    /// <summary>
    /// GUID-ы типов, атрибутов и связей для работы с почтовыми уведомлениями IPS PLM.
    /// </summary>
    public static class MailGuids
    {
        // ============================================================
        // ТИПЫ ОБЪЕКТОВ ПОЧТЫ
        // ============================================================

        /// <summary>
        /// GUID типа объекта "Почтовое сообщение"
        /// </summary>
        public const string MAIL_TYPE = "cad002bd-306c-11d8-b4e9-00304f19f545";

        /// <summary>
        /// GUID типа объекта "Задача"
        /// </summary>
        public const string TASK_TYPE = "cad002b5-306c-11d8-b4e9-00304f19f545";

        /// <summary>
        /// GUID типа объекта "Старт"
        /// </summary>
        public const string START_TYPE = "cad002b3-306c-11d8-b4e9-00304f19f545";

        /// <summary>
        /// GUID типа объекта "Утверждение"
        /// </summary>
        public const string APPROVAL_TYPE = "cad002b4-306c-11d8-b4e9-00304f19f545";

        /// <summary>
        /// Все типы объектов почты
        /// </summary>
        public static readonly string[] ALL_MAIL_TYPES = new[]
        {
            MAIL_TYPE,
            TASK_TYPE,
            START_TYPE,
            APPROVAL_TYPE
        };

        // ============================================================
        // АТРИБУТЫ ПОЧТОВОГО СООБЩЕНИЯ
        // ============================================================

        /// <summary>
        /// Тема сообщения (строка)
        /// </summary>
        public const string ATTR_SUBJECT = "cad002d6-306c-11d8-b4e9-00304f19f545";

        /// <summary>
        /// Текст сообщения
        /// </summary>
        public const string ATTR_BODY = "cad002d2-306c-11d8-b4e9-00304f19f545";

        /// <summary>
        /// Отправитель (ссылка на пользователя)
        /// </summary>
        public const string ATTR_SENDER = "cad002c9-306c-11d8-b4e9-00304f19f545";

        /// <summary>
        /// Получатель (ссылка на пользователя)
        /// </summary>
        public const string ATTR_RECIPIENT = "cad002ca-306c-11d8-b4e9-00304f19f545";

        /// <summary>
        /// Дата создания объекта (системный атрибут)
        /// </summary>
        public const string ATTR_DATE = "cad0013c-306c-11d8-b4e9-00304f19f545";

        /// <summary>
        /// Приоритет письма (целое число)
        /// </summary>
        public const string ATTR_PRIORITY = "cad002d1-306c-11d8-b4e9-00304f19f545";

        /// <summary>
        /// Вложения (целое число - количество)
        /// </summary>
        public const string ATTR_ATTACHMENTS = "cad002d7-306c-11d8-b4e9-00304f19f545";

        /// <summary>
        /// Процесс (ссылка на объект процесса)
        /// </summary>
        public const string ATTR_PROCESS = "cad002ce-306c-11d8-b4e9-00304f19f545";
    }
}
