namespace EzShot.Core.Activation;

public sealed class ExternalEditQueue
{
    private readonly int _capacity;
    private readonly Queue<ExternalEditRequest> _pending = new();
    private readonly Dictionary<Guid, ExternalEditRequest> _known = new();
    private readonly Queue<Guid> _completed = new();
    private int _active;
    public bool IsReady { get; set; }
    public bool IsClosed { get; private set; }

    // 대기 및 실행 요청을 합산하는 유한 큐를 만듭니다.
    public ExternalEditQueue(int capacity = 16)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
    }

    // 동일 요청 재전송은 재실행하지 않고 기존 접수 결과를 돌려줍니다.
    public ExternalEditAcknowledgement Enqueue(ExternalEditRequest request)
    {
        if (IsClosed) return new("unavailable", "앱이 종료 중입니다.");
        if (_known.TryGetValue(request.RequestId, out var existing))
            return existing == request ? new("accepted", null) : new("invalid", "요청 식별자가 다른 요청에 이미 사용되었습니다.");
        var validation = request.Validate();
        if (!validation.IsAccepted) return validation;
        if (_pending.Count + _active >= _capacity) return new("queue-full", "편집 요청이 많습니다. 잠시 후 다시 시도해 주세요.");
        _known.Add(request.RequestId, request);
        _pending.Enqueue(request);
        return new("accepted", null);
    }

    // 초기화가 완료되고 실행 중인 요청이 없을 때 다음 요청을 꺼냅니다.
    public bool TryDequeue(out ExternalEditRequest? request)
    {
        request = null;
        if (IsClosed || !IsReady || _active != 0 || !_pending.TryDequeue(out request)) return false;
        _active = 1;
        return true;
    }

    // 최근 완료 요청 천 개를 보관하여 접수 응답 유실에 따른 중복 실행을 막습니다.
    public void Complete(ExternalEditRequest request)
    {
        _active = 0;
        _completed.Enqueue(request.RequestId);
        while (_completed.Count > 1024) _known.Remove(_completed.Dequeue());
    }

    // 종료 후 새 요청과 대기 요청의 실행을 막습니다.
    public void Close()
    {
        IsClosed = true;
        _pending.Clear();
        _known.Clear();
        _completed.Clear();
    }
}
