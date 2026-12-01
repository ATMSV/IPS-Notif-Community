using System;
using System.ComponentModel;

namespace IPS_Notif.Entities
{
    /// <summary>
    /// Модель уведомления (почтового сообщения)
    /// </summary>
    public class NotificationItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>
        /// ID объекта в IPS PLM
        /// </summary>
        public long ObjectId { get; set; }
        internal InboxKind Kind { get; set; }

        private string _subject;
        /// <summary>
        /// Тема сообщения
        /// </summary>
        public string Subject
        {
            get => _subject;
            set
            {
                if (_subject != value)
                {
                    _subject = value;
                    OnPropertyChanged(nameof(Subject));
                }
            }
        }

        private string _body;
        /// <summary>
        /// Текст сообщения
        /// </summary>
        public string Body
        {
            get => _body;
            set
            {
                if (_body != value)
                {
                    _body = value;
                    OnPropertyChanged(nameof(Body));
                    OnPropertyChanged(nameof(Preview));
                }
            }
        }

        /// <summary>
        /// Превью текста (первые 100 символов)
        /// </summary>
        public string Preview
        {
            get
            {
                if (string.IsNullOrEmpty(_body))
                    return string.Empty;

                var clean = _body.Replace("\r", " ").Replace("\n", " ");
                return clean.Length > 100 ? clean.Substring(0, 100) + "..." : clean;
            }
        }

        private string _senderName;
        /// <summary>
        /// Имя отправителя
        /// </summary>
        public string SenderName
        {
            get => _senderName;
            set
            {
                if (_senderName != value)
                {
                    _senderName = value;
                    OnPropertyChanged(nameof(SenderName));
                }
            }
        }

        /// <summary>
        /// ID отправителя
        /// </summary>
        public long SenderId { get; set; }

        /// <summary>
        /// ID получателя
        /// </summary>
        public long RecipientId { get; set; }

        private DateTime _createdDate;
        /// <summary>
        /// Дата создания
        /// </summary>
        public DateTime CreatedDate
        {
            get => _createdDate;
            set
            {
                if (_createdDate != value)
                {
                    _createdDate = value;
                    OnPropertyChanged(nameof(CreatedDate));
                    OnPropertyChanged(nameof(DateDisplay));
                }
            }
        }

        /// <summary>
        /// Отображаемая дата
        /// </summary>
        public string DateDisplay
        {
            get
            {
                if (_createdDate.Date == DateTime.Today)
                    return _createdDate.ToString("HH:mm");
                if (_createdDate.Date == DateTime.Today.AddDays(-1))
                    return "Вчера " + _createdDate.ToString("HH:mm");
                return _createdDate.ToString("dd.MM.yyyy HH:mm");
            }
        }

        private bool _isRead;
        /// <summary>
        /// Прочитано ли сообщение
        /// </summary>
        public bool IsRead
        {
            get => _isRead;
            set
            {
                if (_isRead != value)
                {
                    _isRead = value;
                    OnPropertyChanged(nameof(IsRead));
                    OnPropertyChanged(nameof(FontWeight));
                }
            }
        }

        /// <summary>
        /// Толщина шрифта (Bold для непрочитанных)
        /// </summary>
        public string FontWeight => _isRead ? "Normal" : "Bold";

        private int _priority;
        /// <summary>
        /// Приоритет (0 - обычный, выше - важнее)
        /// </summary>
        public int Priority
        {
            get => _priority;
            set
            {
                if (_priority != value)
                {
                    _priority = value;
                    OnPropertyChanged(nameof(Priority));
                    OnPropertyChanged(nameof(IsHighPriority));
                }
            }
        }

        /// <summary>
        /// Высокий приоритет
        /// </summary>
        public bool IsHighPriority => _priority > 0;

        /// <summary>
        /// Количество вложений
        /// </summary>
        public int AttachmentsCount { get; set; }

        /// <summary>
        /// Есть вложения
        /// </summary>
        public bool HasAttachments => AttachmentsCount > 0;

        protected void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    internal enum InboxKind
    {
        Unknown,
        Mail,
        Task,
        Start,
        Approval
    }
}
