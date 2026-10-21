//! Explicitly configured, bounded DimOS transport. Delivery never implies robot execution.
use crate::{
    dimos::Message,
    lease::{MAX_CLIENTS, Policy, SILENCE, Stamp},
};
use anyhow::{Result, ensure};
use futures::{SinkExt, StreamExt};
use std::{
    collections::BTreeSet,
    sync::{Arc, Mutex},
    time::{Duration, Instant},
};
use tokio::{
    net::TcpStream,
    sync::{Notify, mpsc, oneshot, watch},
};
use tokio_tungstenite::{MaybeTlsStream, WebSocketStream, tungstenite::client::IntoClientRequest};
const SEND_TIMEOUT: Duration = Duration::from_millis(250);
const CONNECT_TIMEOUT: Duration = Duration::from_secs(2);
const RECONNECT: Duration = Duration::from_millis(500);
type Reply = oneshot::Sender<Result<()>>;
struct Command {
    stamp: Stamp,
    message: Message,
    encoded: String,
    reply: Reply,
}
#[derive(Default)]
struct State {
    policy: Policy,
    next: u64,
    connected: bool,
    stop_pending: bool,
    stop_replies: Vec<(u64, Reply)>,
    waiting: BTreeSet<u64>,
}
struct Core {
    state: Mutex<State>,
    priority: Notify,
    normal: mpsc::Sender<Command>,
    status: watch::Sender<bool>,
}
pub struct Adapter {
    core: Arc<Core>,
    shutdown: watch::Sender<bool>,
    task: Option<tokio::task::JoinHandle<()>>,
}
#[derive(Clone)]
pub struct Handle(Arc<Core>);
#[derive(Clone)]
pub struct Client(Arc<Registration>);
struct Registration {
    id: u64,
    core: Arc<Core>,
}
impl Drop for Registration {
    fn drop(&mut self) {
        let mut state = self.core.state.lock().unwrap();
        if state.policy.disconnect(self.id) {
            state.stop_pending = true;
            self.core.priority.notify_one();
        }
    }
}
impl Adapter {
    /// Calling this is the opt-in boundary. There is no implicit robot discovery.
    pub fn connect(endpoint: String) -> Result<Self> {
        ensure!(endpoint.len() <= 4096, "DimOS endpoint too long");
        let request = endpoint
            .as_str()
            .into_client_request()
            .map_err(|_| anyhow::anyhow!("Invalid DimOS endpoint"))?;
        ensure!(
            request.uri().scheme_str() == Some("ws"),
            "DimOS transport currently requires ws"
        );
        let (normal, rx) = mpsc::channel(32);
        let (status, _) = watch::channel(false);
        let core = Arc::new(Core {
            state: Mutex::new(State::default()),
            priority: Notify::new(),
            normal,
            status,
        });
        let (shutdown, stop) = watch::channel(false);
        let task = tokio::spawn(run(core.clone(), endpoint, rx, stop));
        Ok(Self {
            core,
            shutdown,
            task: Some(task),
        })
    }
    pub fn handle(&self) -> Handle {
        Handle(self.core.clone())
    }
    pub fn subscribe(&self) -> watch::Receiver<bool> {
        self.handle().subscribe()
    }
    pub fn connected(&self) -> bool {
        self.handle().connected()
    }
    pub fn register(&self) -> Result<Client> {
        self.handle().register()
    }
    pub async fn shutdown(mut self) {
        let _ = self.shutdown.send(true);
        if let Some(task) = self.task.take() {
            let _ = task.await;
        }
    }
}
impl Handle {
    pub fn subscribe(&self) -> watch::Receiver<bool> {
        self.0.status.subscribe()
    }
    pub fn connected(&self) -> bool {
        self.0.state.lock().unwrap().connected
    }
    pub fn register(&self) -> Result<Client> {
        let mut state = self.0.state.lock().unwrap();
        state.next = state
            .next
            .checked_add(1)
            .ok_or_else(|| anyhow::anyhow!("Controller IDs exhausted"))?;
        let id = state.next;
        state.policy.register(id)?;
        Ok(Client(Arc::new(Registration {
            id,
            core: self.0.clone(),
        })))
    }
    /// Invalidate queued commands and request one priority stop (e.g. source switch).
    /// This synchronous wake is not a delivery acknowledgment.
    pub fn stop_all(&self) {
        let mut state = self.0.state.lock().unwrap();
        state.policy.stop_all();
        state.stop_pending = true;
        self.0.priority.notify_one();
    }
}
impl Drop for Adapter {
    fn drop(&mut self) {
        let _ = self.shutdown.send(true);
    }
}
impl Client {
    /// Revoke this session immediately, even if an in-flight delivery owns a cloned handle.
    /// No remote delivery is claimed; the actor prioritizes an owner Stop before new motion.
    pub fn disconnect(&self) {
        let mut state = self.0.core.state.lock().unwrap();
        if state.policy.disconnect(self.0.id) {
            state.stop_pending = true;
            self.0.core.priority.notify_one();
        }
    }
    /// Admit/stamp synchronously, before an executor can defer polling past a Stop.
    /// Only the delivery acknowledgment is asynchronous.
    pub fn send(
        &self,
        message: Message,
    ) -> impl std::future::Future<Output = Result<()>> + Send + 'static {
        let pending = if matches!(message, Message::Stop) {
            self.enqueue_stop()
        } else {
            self.enqueue(message)
        };
        async move {
            pending?
                .await
                .map_err(|_| anyhow::anyhow!("DimOS transport stopped"))?
        }
    }
    fn enqueue(&self, message: Message) -> Result<oneshot::Receiver<Result<()>>> {
        let encoded = message.encode()?;
        let (reply, result) = oneshot::channel();
        {
            let state = self.0.core.state.lock().unwrap();
            ensure!(state.connected, "DimOS unavailable");
            let stamp = state.policy.stamp(self.0.id, Instant::now())?;
            self.0
                .core
                .normal
                .try_send(Command {
                    stamp,
                    message,
                    encoded,
                    reply,
                })
                .map_err(|_| anyhow::anyhow!("DimOS command queue full or closed"))?;
        }
        Ok(result)
    }
    pub fn stop(&self) -> impl std::future::Future<Output = Result<()>> + Send + 'static {
        let pending = self.enqueue_stop();
        async move {
            pending?
                .await
                .map_err(|_| anyhow::anyhow!("DimOS transport stopped"))?
        }
    }
    fn enqueue_stop(&self) -> Result<oneshot::Receiver<Result<()>>> {
        let (reply, result) = oneshot::channel();
        {
            let mut state = self.0.core.state.lock().unwrap();
            ensure!(!state.waiting.contains(&self.0.id), "Stop already pending");
            ensure!(
                state.waiting.len() < MAX_CLIENTS,
                "Stop acknowledgement capacity exhausted"
            );
            let stamp = state.policy.stamp(self.0.id, Instant::now())?;
            state.policy.stop(
                self.0.id,
                stamp
                    .epoch
                    .checked_add(1)
                    .ok_or_else(|| anyhow::anyhow!("Stop epoch exhausted"))?,
            )?;
            state.stop_pending = true;
            state.waiting.insert(self.0.id);
            state.stop_replies.push((self.0.id, reply));
            self.0.core.priority.notify_one();
        }
        Ok(result)
    }
}
type Socket = WebSocketStream<MaybeTlsStream<TcpStream>>;
async fn deliver(socket: &mut Socket, encoded: String) -> bool {
    matches!(
        tokio::time::timeout(SEND_TIMEOUT, socket.send(encoded.into())).await,
        Ok(Ok(()))
    )
}
fn lost(core: &Core) {
    let mut state = core.state.lock().unwrap();
    state.connected = false;
    state.policy.transport_lost();
    core.status.send_replace(false);
}
fn take_stop(core: &Core) -> Option<Vec<(u64, Reply)>> {
    let mut state = core.state.lock().unwrap();
    if !state.stop_pending {
        return None;
    }
    state.stop_pending = false;
    let replies = std::mem::take(&mut state.stop_replies);
    Some(replies)
}
fn reply_stop(core: &Core, replies: Vec<(u64, Reply)>, ok: bool) {
    let mut state = core.state.lock().unwrap();
    for (id, reply) in replies {
        state.waiting.remove(&id);
        let _ = reply.send(if ok {
            Ok(())
        } else {
            Err(anyhow::anyhow!("DimOS stop not delivered"))
        });
    }
}
async fn run(
    core: Arc<Core>,
    endpoint: String,
    mut commands: mpsc::Receiver<Command>,
    mut shutdown: watch::Receiver<bool>,
) {
    'outer: loop {
        if *shutdown.borrow() {
            break;
        }
        let connection = tokio::select! {biased;
            _=shutdown.changed()=>break,
            result=tokio::time::timeout(CONNECT_TIMEOUT,tokio_tungstenite::connect_async_with_config(endpoint.as_str(), Some(
                tokio_tungstenite::tungstenite::protocol::WebSocketConfig::default()
                    .read_buffer_size(4096).write_buffer_size(4096).max_write_buffer_size(65536)
                    .max_message_size(Some(4096)).max_frame_size(Some(4096))
            ), false))=>result,
        };
        let mut socket = match connection {
            Ok(Ok((socket, _))) => socket,
            _ => {
                lost(&core);
                if let Some(replies) = take_stop(&core) {
                    reply_stop(&core, replies, false);
                }
                while let Ok(command) = commands.try_recv() {
                    let _ = command
                        .reply
                        .send(Err(anyhow::anyhow!("DimOS unavailable")));
                }
                tokio::select! {biased; _=shutdown.changed()=>break, _=core.priority.notified()=>{}, _=tokio::time::sleep(RECONNECT)=>{}}
                continue;
            }
        };
        // Establish an explicit stopped baseline before accepting any new motion.
        if !deliver(&mut socket, Message::Stop.encode().unwrap()).await {
            lost(&core);
            tokio::select! {biased; _=shutdown.changed()=>break, _=tokio::time::sleep(RECONNECT)=>{}}
            continue;
        }
        core.state.lock().unwrap().connected = true;
        core.status.send_replace(true);
        loop {
            if *shutdown.borrow() {
                let ok = deliver(&mut socket, Message::Stop.encode().unwrap()).await;
                if let Some(replies) = take_stop(&core) {
                    reply_stop(&core, replies, ok);
                }
                lost(&core);
                break 'outer;
            }
            let expired = { core.state.lock().unwrap().policy.expired(Instant::now()) };
            if expired {
                core.state.lock().unwrap().stop_pending = true;
            }
            if let Some(replies) = take_stop(&core) {
                let ok = deliver(&mut socket, Message::Stop.encode().unwrap()).await;
                reply_stop(&core, replies, ok);
                if !ok {
                    lost(&core);
                    break;
                }
                continue;
            }
            let deadline = core
                .state
                .lock()
                .unwrap()
                .policy
                .deadline()
                .unwrap_or_else(|| Instant::now() + SILENCE);
            tokio::select! {biased;
                _=shutdown.changed()=>{},
                _=core.priority.notified()=>{},
                _=tokio::time::sleep_until(deadline.into())=>{},
                incoming=socket.next()=>{
                    match incoming {
                        Some(Ok(tokio_tungstenite::tungstenite::Message::Ping(bytes)))=>{
                            if !matches!(tokio::time::timeout(SEND_TIMEOUT,socket.send(tokio_tungstenite::tungstenite::Message::Pong(bytes))).await,Ok(Ok(()))) {lost(&core);break;}
                        }
                        Some(Ok(tokio_tungstenite::tungstenite::Message::Close(_)))|Some(Err(_))|None=>{lost(&core);break;}
                        _=>{}
                    }
                },
                command=commands.recv()=>{
                    let Some(command)=command else {lost(&core);break 'outer;};
                    let admitted={
                        let mut state=core.state.lock().unwrap();
                        match command.message {
                            Message::Twist{..}=>state.policy.twist(command.stamp,Instant::now()),
                            Message::Click{..}=>state.policy.click(command.stamp,Instant::now()),
                            Message::Heartbeat{..}=>state.policy.heartbeat(command.stamp,Instant::now()),
                            Message::Stop=>unreachable!(),
                        }
                    };
                    if let Err(error)=admitted {let _=command.reply.send(Err(error));continue;}
                    let ok=deliver(&mut socket,command.encoded).await;
                    let _=command.reply.send(if ok {Ok(())} else {Err(anyhow::anyhow!("DimOS command not delivered"))});
                    if !ok {lost(&core);break;}
                }
            }
        }
    }
    lost(&core);
    if let Some(replies) = take_stop(&core) {
        reply_stop(&core, replies, false);
    }
    commands.close();
    while let Some(command) = commands.recv().await {
        let _ = command
            .reply
            .send(Err(anyhow::anyhow!("DimOS transport stopped")));
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::Value;
    use tokio::net::TcpListener;
    async fn receive(rx: &mut mpsc::Receiver<Value>) -> Value {
        tokio::time::timeout(Duration::from_secs(3), rx.recv())
            .await
            .unwrap()
            .unwrap()
    }
    async fn ready(adapter: &Adapter) {
        tokio::time::timeout(Duration::from_secs(3), async {
            while !adapter.connected() {
                tokio::time::sleep(Duration::from_millis(5)).await;
            }
        })
        .await
        .unwrap();
    }
    async fn mock() -> (String, mpsc::Receiver<Value>, tokio::task::JoinHandle<()>) {
        let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
        let endpoint = format!("ws://{}/ws", listener.local_addr().unwrap());
        let (tx, rx) = mpsc::channel(128);
        let task = tokio::spawn(async move {
            while let Ok((stream, _)) = listener.accept().await {
                let mut socket = tokio_tungstenite::accept_async(stream).await.unwrap();
                while let Some(Ok(message)) = socket.next().await {
                    if let Ok(text) = message.into_text()
                        && tx.send(serde_json::from_str(&text).unwrap()).await.is_err()
                    {
                        return;
                    }
                }
            }
        });
        (endpoint, rx, task)
    }
    #[tokio::test]
    async fn actual_websocket_shapes_heartbeat_silence_and_owner_disconnect() -> Result<()> {
        let (endpoint, mut rx, mock) = mock().await;
        let adapter = Adapter::connect(endpoint)?;
        let owner = adapter.register()?;
        let other = adapter.register()?;
        ready(&adapter).await;
        assert_eq!(receive(&mut rx).await["type"], "stop");
        owner
            .send(Message::twist([0.2, 0., 0.], [0., 0., 0.4])?)
            .await?;
        let wire = receive(&mut rx).await;
        assert_eq!(wire["type"], "twist");
        assert_eq!(wire["linear_x"], 0.2);
        assert!(
            other
                .send(Message::Heartbeat { timestamp_ms: 1 })
                .await
                .is_err()
        );
        tokio::time::sleep(Duration::from_millis(60)).await;
        let takeover = other.send(Message::twist([0.4, 0., 0.], [0.; 3])?).await;
        assert!(
            takeover
                .unwrap_err()
                .to_string()
                .contains("Another controller")
        );
        tokio::time::sleep(Duration::from_millis(140)).await;
        owner.send(Message::Heartbeat { timestamp_ms: 2 }).await?;
        assert_eq!(receive(&mut rx).await["type"], "heartbeat");
        // The heartbeat at 200ms cannot postpone the original 500ms
        // motion deadline to 700ms. Only a new admitted Twist renews it.
        assert_eq!(
            tokio::time::timeout(Duration::from_millis(400), receive(&mut rx)).await?["type"],
            "stop"
        );
        owner.send(Message::twist([0.1, 0., 0.], [0.; 3])?).await?;
        assert_eq!(receive(&mut rx).await["type"], "twist");
        drop(other);
        assert!(
            tokio::time::timeout(Duration::from_millis(30), rx.recv())
                .await
                .is_err()
        );
        drop(owner);
        assert_eq!(receive(&mut rx).await["type"], "stop");
        adapter.shutdown().await;
        assert_eq!(receive(&mut rx).await["type"], "stop");
        mock.abort();
        Ok(())
    }
    #[tokio::test]
    async fn priority_stop_invalidates_all_queued_clients_and_pressure_is_bounded() -> Result<()> {
        let (endpoint, mut rx, mock) = mock().await;
        let adapter = Adapter::connect(endpoint)?;
        let a = adapter.register()?;
        let b = adapter.register()?;
        ready(&adapter).await;
        receive(&mut rx).await;
        // Poll all sends without yielding to the worker, then admit a priority stop.
        use std::{
            future::Future,
            task::{Context, Poll},
        };
        let mut sends: Vec<_> = (0..40)
            .map(|_| Box::pin(b.send(Message::twist([1., 0., 0.], [0.; 3]).unwrap())))
            .collect();
        let waker = futures::task::noop_waker();
        let mut context = Context::from_waker(&waker);
        let mut pressure = 0;
        sends.retain_mut(|send| match send.as_mut().poll(&mut context) {
            Poll::Ready(result) => {
                assert!(result.is_err());
                pressure += 1;
                false
            }
            Poll::Pending => true,
        });
        assert_eq!(pressure, 8);
        assert_eq!(sends.len(), 32);
        let mut stop = Box::pin(a.stop());
        assert!(stop.as_mut().poll(&mut context).is_pending());
        stop.await?;
        for send in sends {
            assert!(send.await.is_err());
        }
        assert_eq!(receive(&mut rx).await["type"], "stop");
        assert!(
            tokio::time::timeout(Duration::from_millis(100), rx.recv())
                .await
                .is_err()
        );
        // Input created after Stop gets the new generation and may move again.
        b.send(Message::twist([0.1, 0., 0.], [0.; 3])?).await?;
        assert_eq!(receive(&mut rx).await["type"], "twist");
        adapter.shutdown().await;
        mock.abort();
        Ok(())
    }
    #[tokio::test]
    async fn unpolled_old_input_cannot_acquire_the_post_stop_generation() -> Result<()> {
        let (endpoint, mut rx, mock) = mock().await;
        let adapter = Adapter::connect(endpoint)?;
        let old_owner = adapter.register()?;
        let stopping_owner = adapter.register()?;
        ready(&adapter).await;
        receive(&mut rx).await;
        // Neither delivery future is polled before the priority stop is admitted.
        let old = old_owner.send(Message::twist([0.5, 0., 0.], [0.; 3])?);
        let stop = stopping_owner.stop();
        stop.await?;
        assert!(old.await.is_err());
        assert_eq!(receive(&mut rx).await["type"], "stop");
        assert!(
            tokio::time::timeout(Duration::from_millis(100), rx.recv())
                .await
                .is_err()
        );
        adapter.shutdown().await;
        mock.abort();
        Ok(())
    }
    #[tokio::test]
    async fn unavailable_never_acknowledges_delivery_or_retains_motion() -> Result<()> {
        let listener = TcpListener::bind("127.0.0.1:0").await?;
        let address = listener.local_addr()?;
        drop(listener);
        let adapter = Adapter::connect(format!("ws://{address}/ws"))?;
        let client = adapter.register()?;
        assert!(
            client
                .send(Message::twist([1., 0., 0.], [0.; 3])?)
                .await
                .is_err()
        );
        assert!(
            tokio::time::timeout(Duration::from_secs(3), client.stop())
                .await?
                .is_err()
        );
        adapter.shutdown().await;
        Ok(())
    }
    #[tokio::test]
    async fn explicit_session_revocation_stops_owner_despite_cloned_delivery_handles() -> Result<()>
    {
        let (endpoint, mut rx, mock) = mock().await;
        let adapter = Adapter::connect(endpoint)?;
        ready(&adapter).await;
        assert_eq!(receive(&mut rx).await["type"], "stop");
        let owner = adapter.register()?;
        let retained = owner.clone();
        owner.send(Message::twist([0.1, 0., 0.], [0.; 3])?).await?;
        assert_eq!(receive(&mut rx).await["type"], "twist");
        let observer = adapter.register()?;
        observer.disconnect();
        assert!(
            tokio::time::timeout(Duration::from_millis(50), rx.recv())
                .await
                .is_err()
        );
        owner.disconnect();
        assert_eq!(receive(&mut rx).await["type"], "stop");
        assert!(
            retained
                .send(Message::twist([1., 0., 0.], [0.; 3])?)
                .await
                .is_err()
        );
        drop(owner);
        drop(retained);
        adapter.shutdown().await;
        mock.abort();
        Ok(())
    }
}
