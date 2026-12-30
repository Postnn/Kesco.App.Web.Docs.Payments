(() => {
    window.paymentDownload = bytes => {
        if (!(bytes instanceof Uint8Array) || !bytes.length) throw new Error("Пустой файл")
        const link=document.createElement('a')
        const url=URL.createObjectURL(new Blob([bytes],{type:'application/octet-stream'}))
        try {
            link.href=url
            link.download='1с_to_kl.txt'
            document.body.appendChild(link)
            link.click()
        } finally {
            link.remove()
            setTimeout(()=>URL.revokeObjectURL(url),60000)
        }
    }
    let pending
    window.paymentSaved = async function (origin,delivery) {
        const query = new URL(location.href).searchParams
        const local = query.get('_clayParentRefresh')
        const attempt = query.get('_docAttempt')
        if (!local && !attempt) return true
        if (!window.opener || window.opener.closed) return false
        if (local) {
            try { return await opener.clayFormWindow.refreshOpenedChild(window,local) === true }
            catch { return false }
        }
        if (!origin || new URL(origin).origin!==origin || !/^[0-9a-f]{32}$/.test(attempt)) return false
        if (pending) return false
        const owner=window.opener
        pending=true
        return new Promise(resolve=>{
            let count=0
            function done(ok) {
                removeEventListener('message',ack)
                clearInterval(timer)
                pending=false
                resolve(ok)
            }
            function ack(e) {
                if(e.source===owner && e.origin===origin && e.data?.kind==='clay.document.read' &&
                    e.data.attempt===attempt && e.data.delivery===delivery)done(true)
            }
            function send(){
                if(owner.closed || ++count>4) return done(false)
                owner.postMessage({kind:'clay.document.changed',attempt,delivery},origin)
            }
            addEventListener('message',ack)
            const timer=setInterval(send,750)
            send()
        })
    }
})()
window.paymentFocus = () => document.querySelector(".bank .filter input")?.focus()

// Совместимый переход в редактор строки. Пара числовых ключей не является разрешением на изменение.
window.paymentPosition = (() => {
    const attempts = new WeakMap()
    return {
        open(url, owner, section, row, receiver) {
            const target = new URL(url, document.baseURI)
            if (target.origin !== location.origin) return false
            const child = window.open(target.href, '_blank', 'popup,width=600,height=320')
            if (!child) return false
            attempts.set(child,{owner, section, row, receiver})
            return true
        },
        async request(owner, section, row) {
            try {
                if (!opener || opener.closed || opener.location.origin !== location.origin) return false
                return await opener.paymentPosition.receive(window,owner,section,row)
            } catch { return false }
        },
        async receive(child,owner,section,row) {
            const state=attempts.get(child)
            if (!state || child.closed || child.opener!==window || child.location.origin!==location.origin ||
                state.owner!==owner || state.section!==section || state.row!==row) return false
            attempts.delete(child)
            return state.receiver.invokeMethodAsync('OpenPositionAsync',owner,section,row)
        }
    }
})()
