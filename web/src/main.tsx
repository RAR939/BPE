import { createRoot } from 'react-dom/client'
import type { ComponentType } from 'react'
import { BrowserRouter, NavLink, Route, Routes, Link } from 'react-router-dom'
import { UserProvider, useUser } from './shared/user'
import { UsersPage } from './execution/UsersPage'
import { StartPage } from './execution/StartPage'
import { InstancePage } from './execution/InstancePage'
import { TasksPage } from './execution/TasksPage'
import './execution/styles.css'
const editors = import.meta.glob<{ EditorPage?: ComponentType }>('./editor/EditorPage.tsx', { eager: true })
const EditorPage = editors['./editor/EditorPage.tsx']?.EditorPage
function App() {
  const { userId, setUserId, users, can } = useUser()
  return <><header className="app-header"><Link className="brand" to="/">BPE <span>Движок процессов</span></Link><nav aria-label="Разделы"><NavLink to="/" end>Запуск</NavLink>{EditorPage && <NavLink to="/editor">Редактор</NavLink>}<NavLink to="/tasks">Задачи</NavLink><NavLink to="/users">Пользователи</NavLink></nav><label className="user-picker">Демопользователь<select value={userId} onChange={e => setUserId(e.target.value)}>{users.map(user => <option key={user.id} value={user.id}>{user.name} ({user.id})</option>)}</select></label></header>
    <main className="app-main"><Routes key={userId}><Route path="/" element={<StartPage/>}/><Route path="/tasks" element={<TasksPage/>}/><Route path="/users" element={<UsersPage/>}/><Route path="/instances/:id" element={<InstancePage/>}/><Route path="/editor" element={EditorPage ? (can('publish-process') ? <EditorPage/> : <p>Для работы в редакторе требуется право публикации схем.</p>) : <p>Редактор ещё не подключён.</p>}/><Route path="*" element={<p>Страница не найдена. <Link to="/">На главную</Link></p>}/></Routes></main></>
}
const root = document.getElementById('root')
if (!root) throw new Error('Не найден контейнер приложения.')
createRoot(root).render(<BrowserRouter><UserProvider><App/></UserProvider></BrowserRouter>)
